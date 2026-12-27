using System.Security.Cryptography;
using System.Text.Json;
using Correspo.Shell;
using Correspo.Surface;
using MimeKit;

namespace Correspo.Verify;

/// <summary>Mail steps the preference checks need. Kept here so this folder builds without the other parts.</summary>
static class Post
{
    public const string Sam = "sam.haddad@northline.example", Dana = "dana.whitfield@cove.example", Route = "Cove Energy | AR26 | Design route 03";

    public static async Task<ComposeView> ComposedAsync(this MainWindow main, ComposeView? not = null)
    {
        await World.UntilAsync(() => main.Compose is { Ready: true } c && c != not && c.Editor.CoreWebView2 != null, "the composer", 20); await World.SettleAsync(60); return main.Compose!;
    }
    public static async Task ShownAsync(this MainWindow main, string subject, Func<MessageHeader, bool> which)
    {
        main.SubjectQuery.Text = subject; var folder = main.SubjectList.Items.Cast<SubjectItem>().First(s => s.Folder.Name == subject && !s.Holds); main.SubjectList.SelectedItem = folder;
        await World.UntilAsync(() => main.Place.Scope.Id == folder.Folder.Id && main.Rows.Count >= folder.Folder.Count, "the subject");
        var item = main.Rows.First(r => which(r.Header)); main.List.SelectedItem = item;
        await World.UntilAsync(() => main.Reader.Row?.Key == item.Key && main.Reader.Body.Shown == item.Key, "the message");
    }
    public static async Task<string> EvalAsync(this MailEditorView editor, string code) => JsonSerializer.Deserialize<string>(await editor.CoreWebView2!.ExecuteScriptAsync($"String({code})")) ?? "";
    public static async Task WriteAsync(this MailEditorView editor, string text)
    {
        await editor.FocusAsync(true); await editor.EvalAsync($"document.execCommand('insertText', false, {JsonSerializer.Serialize(text)})"); await World.SettleAsync(60);
    }
    /// <summary>Raises the browser's own paste event with this content. The system clipboard stays untouched.</summary>
    public static async Task PastedAsync(this MailEditorView editor, string html, string text)
    {
        await editor.CoreWebView2!.ExecuteScriptAsync($$"""
            (() => { const d = new DataTransfer(); d.setData('text/html', {{JsonSerializer.Serialize(html)}}); d.setData('text/plain', {{JsonSerializer.Serialize(text)}});
              document.querySelector('[contenteditable]').dispatchEvent(new ClipboardEvent('paste', { clipboardData: d, bubbles: true, cancelable: true })); })()
            """);
    }
    public static List<MimeMessage> Delivered(this World w, string account, string subject) => w.Service.Inspect(account).Where(i => i.Folder.Kind is not (FolderKind.Sent or FolderKind.Outbox or FolderKind.Drafts))
        .Select(i => MimeMessage.Load(new MemoryStream(i.Mime))).Where(m => m.Subject == subject).ToList();
    public static byte[] Content(MimePart part) { using var s = new MemoryStream(); part.Content!.DecodeTo(s); return s.ToArray(); }
    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
