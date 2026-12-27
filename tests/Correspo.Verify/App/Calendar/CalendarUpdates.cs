using System.Windows;
using System.Windows.Controls;
using Correspo.Shell;
using static Correspo.Verify.CalendarKit;

namespace Correspo.Verify;

/// <summary>Who hears of a change to a meeting: people who came or left, or everyone.</summary>
sealed class CalendarUpdates : IChecks
{
    public string Area => "Meeting updates";
    public int Minimum => 14;
    public int Order => 606;

    public async Task RunAsync(Suite s)
    {
        MeetingForms.Quiet = true; await using var w = await World.OpenAsync(s, "updates", prefs: p => p.Theme = "Light"); var view = await CalendarAsync(w); var book = view.Book;
        int answer = 0; Dialog.Asked.Clear(); Dialog.Answer = (_, _) => answer; var day = NextMonday(book.Today).AddDays(14).AddHours(10); await GoAsync(view, day.Date); const string title = "Paper choice";
        try
        {
            var m = await EditorAsync(w.Desk, () => book.New(w.Main, day, day.AddHours(1), online: true)); s.Check(m.Link != null && m.LinkButton.IsVisible, "New online meeting opens with the meeting added"); s.Equal("Save", m.SendLabel, "with nobody invited the button saves");
            m.TitleBox.Text = title; m.Required.Input.Focus(); m.Required.Input.Text = Nadia; m.Required.Input.CaretIndex = Nadia.Length; s.Check(await World.SoonAsync(() => m.Required.People.Count == 1) && m.SendLabel == "Send", "an address typed there is invited without Enter, and the button sends", m.SendLabel);
            World.Click(m.SendButton); await ClosedAsync(w.Desk, m); await LoadedAsync(view); s.Check(Dialog.Asked.Count == 0 && Mails(w, Nadia, title) == 1, "a new meeting asks nothing and invites", string.Join("; ", Dialog.Asked));

            async Task<string> ChangeAsync(Action<MeetingWindow> change, int choose, bool stays = false)
            {
                Dialog.Asked.Clear(); answer = choose; var e = await EditorAsync(w.Desk, () => _ = book.OpenAsync(w.Main, Block(view, title).Item.Event)); change(e); await World.SettleAsync(60); World.Click(e.SendButton);
                if (stays) { await World.SettleAsync(500); bool open = w.Desk.Windows.Contains(e); answer = 1; e.Close(); await ClosedAsync(w.Desk, e); return open ? "open" : "closed"; }
                await ClosedAsync(w.Desk, e); await LoadedAsync(view); return string.Join("; ", Dialog.Asked);
            }
            int Updates(string who) => Mails(w, who, "Updated: " + title);
            string asked = await ChangeAsync(e => e.Required.Add([new("Tom Ellery", Tom)]), 0); s.Check(asked.Contains("Who gets the update?"), "somebody added: Correspo asks who gets the update", asked);
            s.Equal((1, 0), (Mails(w, Tom, title) + Updates(Tom), Updates(Nadia)), "only the person added hears of it");
            asked = await ChangeAsync(e => e.Required.Add([new("Priya Raman", Priya)]), 1); s.Check(asked.Contains("Who gets the update?") && Updates(Nadia) == 1 && Updates(Tom) == 1 && Mails(w, Priya, title) + Updates(Priya) == 1, "everyone hears of it when that is the choice", $"Nadia {Updates(Nadia)}, Tom {Updates(Tom)}, Priya {Mails(w, Priya, title)}");
            asked = await ChangeAsync(e => e.Required.Set([.. e.Required.People.Where(p => !p.Same(Tom))], ""), 0); s.Equal((1, 1), (Mails(w, Tom, "Cancelled: " + title), Updates(Nadia)), "somebody removed hears that it is off for them, and the others hear nothing");
            string stayed = await ChangeAsync(e => e.Required.Add([new("Tom Ellery", Tom)]), 2, stays: true); s.Check(stayed == "open" && Block(view, title).Item.Event.Attendees.All(a => !a.Address.Same(Tom)), "Keep editing sends nothing and leaves the window open", stayed);
            int priya = Updates(Priya); asked = await ChangeAsync(e => { e.PlaceBox.Text = "Room 2"; e.Required.Add([new("Tom Ellery", Tom)]); }, 0); s.Check(asked == "" && Updates(Nadia) == 2 && Updates(Priya) == priya + 1, "when something else changed too, everyone hears of it and nothing is asked", $"{asked} Nadia {Updates(Nadia)}, Priya {Updates(Priya)}");
            asked = await ChangeAsync(e => e.ReminderBox.SelectedIndex = 2, 0); s.Check(asked == "" && Updates(Nadia) == 2, "one's own reminder concerns nobody", asked);
        }
        finally { Dialog.Answer = null; }
        // Tab goes from the title to the people.
        var n = await EditorAsync(w.Desk, () => book.New(w.Main, day, day.AddHours(1))); n.TitleBox.Focus(); n.TitleBox.MoveFocus(new(System.Windows.Input.FocusNavigationDirection.Next)); await World.SettleAsync(100); s.Check(n.Required.Input.IsKeyboardFocused, "Tab goes from the title to the people", System.Windows.Input.Keyboard.FocusedElement?.ToString());
        World.Click(n.LinkButton); await World.SettleAsync(100); bool on = n.Link != null; s.Check(on, "Add online meeting adds one with a click"); Dialog.Answer = (_, _) => 1; n.Close(); await ClosedAsync(w.Desk, n); Dialog.Answer = null;
        s.Equal(0, World.Unhandled.Count, "no unhandled errors with updates");
    }
}
