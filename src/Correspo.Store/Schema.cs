namespace Correspo;

/// <summary>Each step takes the index from version n to n + 1. Never edit a released step, add another.</summary>
internal static class Schema
{
    public static readonly string[] Steps =
    [
        """
        CREATE TABLE account(id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE, json TEXT NOT NULL, position INTEGER NOT NULL,
          cursor TEXT, complete INTEGER NOT NULL DEFAULT 0, synced INTEGER, pass INTEGER NOT NULL DEFAULT 0, resetting INTEGER NOT NULL DEFAULT 0);

        -- zone: 0 ordinary, 1 drafts, 2 out of sight (Deleted, Junk, Outbox and anything below them).
        -- position is -1 for a folder that a message names but the provider hasn't listed.
        CREATE TABLE folder(id INTEGER PRIMARY KEY, account INTEGER NOT NULL, name TEXT NOT NULL, parent TEXT, title TEXT NOT NULL,
          kind INTEGER NOT NULL, zone INTEGER NOT NULL, position INTEGER NOT NULL, total INTEGER NOT NULL DEFAULT 0, unread INTEGER NOT NULL DEFAULT 0,
          base_total INTEGER NOT NULL DEFAULT 0, base_unread INTEGER NOT NULL DEFAULT 0, UNIQUE(account, name));

        -- Narrow on purpose, because lists scan it. mid is the Message-ID, or '#account/item' when there is none.
        -- gone hides an item whose permanent deletion the provider hasn't confirmed yet.
        CREATE TABLE message(id INTEGER PRIMARY KEY, account INTEGER NOT NULL, item TEXT NOT NULL, version INTEGER NOT NULL,
          folder INTEGER NOT NULL, zone INTEGER NOT NULL, subject INTEGER NOT NULL, mid TEXT NOT NULL,
          date INTEGER NOT NULL, sent INTEGER NOT NULL, received INTEGER NOT NULL,
          outgoing INTEGER NOT NULL, unread INTEGER NOT NULL, draft INTEGER NOT NULL, flag INTEGER NOT NULL, importance INTEGER NOT NULL,
          files INTEGER NOT NULL, categories TEXT NOT NULL, gone INTEGER NOT NULL DEFAULT 0, pass INTEGER NOT NULL,
          edition INTEGER NOT NULL DEFAULT 0, indexed INTEGER NOT NULL DEFAULT 0, tries INTEGER NOT NULL DEFAULT 0, retry INTEGER NOT NULL DEFAULT 0,
          UNIQUE(account, item));
        CREATE INDEX message_date ON message(date, id);
        CREATE INDEX message_subject ON message(subject, zone, date);
        CREATE INDEX message_folder ON message(folder, gone, unread);
        CREATE INDEX message_mid ON message(mid);
        CREATE INDEX message_waiting ON message(date) WHERE indexed = 0;

        CREATE TABLE header(id INTEGER PRIMARY KEY, json TEXT NOT NULL);
        CREATE TABLE body(id INTEGER PRIMARY KEY, text TEXT NOT NULL);
        -- What the provider last said about an item that has an unconfirmed change on top.
        CREATE TABLE pending(id INTEGER PRIMARY KEY, json TEXT NOT NULL);

        CREATE TABLE topic(id INTEGER PRIMARY KEY, text TEXT NOT NULL UNIQUE);
        CREATE TABLE subject(id INTEGER PRIMARY KEY AUTOINCREMENT, uid TEXT NOT NULL UNIQUE, target INTEGER,
          name TEXT NOT NULL DEFAULT '', key TEXT NOT NULL DEFAULT '', context TEXT NOT NULL DEFAULT '', addresses TEXT NOT NULL DEFAULT '',
          items INTEGER NOT NULL DEFAULT 0, count INTEGER NOT NULL DEFAULT 0, unread INTEGER NOT NULL DEFAULT 0,
          drafts INTEGER NOT NULL DEFAULT 0, latest INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX subject_target ON subject(target) WHERE target IS NOT NULL;
        CREATE INDEX subject_key ON subject(key);
        CREATE TABLE evidence(topic INTEGER NOT NULL, kind TEXT NOT NULL, value TEXT NOT NULL, letter TEXT NOT NULL, subject INTEGER NOT NULL,
          PRIMARY KEY(topic, kind, value, letter, subject)) WITHOUT ROWID;

        -- All three hold folded text only and keep no copy of it. head and words answer whole words, phrases and prefixes, part answers fragments.
        CREATE VIRTUAL TABLE head USING fts5(subject, sender, recipients, copied, files, content='', contentless_delete=1, prefix='1 2 3', tokenize='unicode61 remove_diacritics 0');
        CREATE VIRTUAL TABLE part USING fts5(subject, sender, recipients, copied, files, content='', contentless_delete=1, tokenize='trigram case_sensitive 1');
        CREATE VIRTUAL TABLE words USING fts5(body, content='', contentless_delete=1, prefix='1 2 3', tokenize='unicode61 remove_diacritics 0');

        CREATE TABLE recipient(address TEXT PRIMARY KEY, name TEXT NOT NULL, score REAL NOT NULL, last INTEGER NOT NULL) WITHOUT ROWID;
        """,
        """
        -- Since 0.2, message.subject is 0 for mail that belongs to no subject folder: meeting messages and mail without a subject.
        -- notice is 1 for an automatic reply, receipt or report. It is filed with the email it speaks about and never makes a folder.
        -- Rows from before this step carry -1 until the index has filed them again, which it does when it next opens.
        ALTER TABLE message ADD COLUMN notice INTEGER NOT NULL DEFAULT -1;
        CREATE INDEX message_unfiled ON message(id) WHERE notice < 0;
        """,
        """
        -- Only the kind of an item says that it is a meeting message, no longer the words of its subject. What was kept to weigh those words goes.
        -- Rows that belonged to no folder because of them carry -2 until the next sync has ended, because the service may yet say what they are.
        DELETE FROM evidence WHERE kind IN ('a', 'v');
        UPDATE message SET notice=-2 WHERE subject=0 AND notice=0;
        """,
        """
        -- Since 0.8 the readable form of the newest mail is kept, with the pictures in it, each of them once.
        CREATE TABLE kept(id INTEGER PRIMARY KEY, form INTEGER NOT NULL, size INTEGER NOT NULL, pictures INTEGER NOT NULL, data BLOB NOT NULL);
        CREATE TABLE picture(id INTEGER PRIMARY KEY, hash BLOB NOT NULL UNIQUE, size INTEGER NOT NULL, data BLOB NOT NULL);
        CREATE TABLE shown(message INTEGER NOT NULL, part TEXT NOT NULL, picture INTEGER NOT NULL, mark TEXT, PRIMARY KEY(message, part)) WITHOUT ROWID;
        CREATE INDEX shown_picture ON shown(picture);
        CREATE INDEX shown_mark ON shown(mark) WHERE mark IS NOT NULL;
        -- Some long chains were taken for damaged, and all their pictures were stored as letters. They are read again.
        UPDATE message SET indexed=0, tries=0, retry=0, edition=edition+1 WHERE id IN (SELECT id FROM body WHERE octet_length(text) > 1000000);
        DELETE FROM words WHERE rowid IN (SELECT id FROM body WHERE octet_length(text) > 1000000);
        DELETE FROM body WHERE octet_length(text) > 1000000;
        """,
        """
        -- Since 1.3 the words an email says itself are kept apart from those it only quotes, so that a search can put it first when it says them itself.
        -- own holds them for emails that quote others. quoted is 1 for those, 0 where all of the text is the email's own, and -1 until somebody has looked.
        -- Mail from before this step is looked at in the background, from the text that is here. Until then it counts as saying everything itself.
        ALTER TABLE message ADD COLUMN quoted INTEGER NOT NULL DEFAULT -1;
        CREATE INDEX message_undivided ON message(date) WHERE quoted < 0 AND indexed = 1;
        CREATE VIRTUAL TABLE own USING fts5(body, content='', contentless_delete=1, prefix='1 2 3', tokenize='unicode61 remove_diacritics 0');
        """,
        """
        -- Since 1.4 a folder is made of threads: mail that is linked for certain. Which threads are one folder is decided again when something arrives under their title, so what came first makes no difference.
        -- evidence.subject is evidence.thread from now on. Every folder there was becomes one thread and never comes apart. Drafts and notices get a thread each when the index next opens (thread 0 until then).
        DELETE FROM evidence WHERE kind = 'n' OR kind = 'm' AND value IN (SELECT mid FROM message WHERE draft=1) AND value NOT IN (SELECT mid FROM message WHERE draft=0);
        UPDATE OR IGNORE evidence SET subject=(SELECT target FROM subject s WHERE s.id=evidence.subject) WHERE subject IN (SELECT id FROM subject WHERE target IS NOT NULL);
        DELETE FROM evidence WHERE subject NOT IN (SELECT id FROM subject WHERE target IS NULL);
        CREATE TABLE thread(id INTEGER PRIMARY KEY, subject INTEGER NOT NULL);
        INSERT INTO thread SELECT DISTINCT subject, subject FROM evidence;
        CREATE INDEX thread_subject ON thread(subject);
        ALTER TABLE evidence RENAME COLUMN subject TO thread;
        ALTER TABLE message ADD COLUMN thread INTEGER NOT NULL DEFAULT 0;
        UPDATE message SET thread=subject WHERE subject<>0 AND draft=0 AND notice<>1 AND subject IN (SELECT id FROM thread);
        CREATE INDEX message_thread ON message(thread, date);
        -- The titles with several folders are sorted once more. Until 1.3 an answer could stay in one of its own for good.
        INSERT INTO evidence(topic, kind, value, letter, thread) SELECT 0, 'u', topic, '', 0 FROM evidence WHERE topic<>0 GROUP BY topic HAVING count(DISTINCT thread) > 1;
        INSERT INTO evidence(topic, kind, value, letter, thread) VALUES(0, 'u', '0', '', 0);
        """,
        """
        -- Also since 1.4. A mail service leaves out the files that an email calls a part of its text, such as every PDF sent from an iPhone. The content of the email names them all.
        -- names is what the list shows then, a line for each file, and empty where the service had named them all. An email without a row hasn't been looked at.
        CREATE TABLE enclosed(id INTEGER PRIMARY KEY, names TEXT NOT NULL);
        """,
    ];
}
