
namespace Correspo.Shell;

/// <summary>Finds emails to attach. Lists the latest mail until something is typed. Selecting in the main list would put the draft away.</summary>
static class MailPicker
{
    const int Most = 100;
    public static IReadOnlyList<MessageRow> Ask(FrameWindow owner, Workspace work)
    {
        var d = new Dialog(owner, "Attach an email", 560);
        var query = new TextBox().Id("Pick.Query"); d.Put(Tools.SearchField(query, "Find an email", () => { query.Clear(); query.Focus(); })); IReadOnlyList<string> names = []; _ = NamesAsync();
        async Task NamesAsync() { try { names = [.. (await work.Mailbox.SubjectsAsync(SubjectOrder.LatestActivity, work.Life)).Select(s => s.Shared.Length > 0 ? s.Shared : s.Name)]; } catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or MailException) { } }
        Ghost.On(query, text => work.Mailbox.RecentRecipients(text, 4).Select(p => p.Display).Concat(names));
        var list = d.Put(new ListBox { Height = 340, BorderThickness = new(0), Background = Brushes.Transparent, SelectionMode = SelectionMode.Extended, ItemContainerStyle = (Style)Application.Current.FindResource("Suggestion") }.Named("Emails").Id("Pick.List"), 10);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var note = d.Put(Wrapped("", "Sub", 12), 6); note.Id("Pick.Note");
        var typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) }; var search = new CancellationTokenSource(); string? listed = null;
        async Task FillAsync()
        {
            typing.Stop(); search.Cancel(); search = new(); var token = search.Token; string text = query.Text.Trim();
            try
            {
                var found = await work.Mailbox.ListAsync(text.Length > 0 ? ListScope.Search(text) : ListScope.Latest, BoxFilter.All, token);
                if (token.IsCancellationRequested) return;
                var rows = found.Rows.Where(r => !r.Key.IsLocalDraft && !r.Header.Draft).ToList();
                list.Items.Clear(); foreach (var r in rows.Take(Most)) list.Items.Add(View(r, work.Now));
                list.SelectedIndex = rows.Count > 0 ? 0 : -1; listed = text;
                note.Text = (rows.Count == 0 ? found.Complete ? "Nothing matches." : "Nothing found yet." : rows.Count > Most ? text.Length == 0 ? "These are the latest emails. Type words to find others." : $"The first {Most} of {Plural(rows.Count, "email")}. Type more words to narrow them down." : "") + (found.Complete ? "" : " Mail is still being indexed.");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (ex is not MailException) owner.Desk.Record(ex); list.Items.Clear(); note.Text = "The mail could not be listed. " + Desk.Explain(ex); }
        }
        typing.Tick += (_, _) => _ = FillAsync(); query.TextChanged += (_, _) => { typing.Stop(); typing.Start(); };
        query.PreviewKeyDown += (_, e) =>
        {
            int step = e.Key == Key.Down ? 1 : e.Key == Key.Up ? -1 : 0; if (step == 0 || list.Items.Count == 0) return;
            list.SelectedIndex = Math.Clamp(list.SelectedIndex + step, 0, list.Items.Count - 1); list.ScrollIntoView(list.SelectedItem); e.Handled = true;
        };
        // While a search is running the list still shows the earlier answer, so Enter waits for the new one.
        d.Add("Attach", 1, () => listed == query.Text.Trim() && list.SelectedItem != null, true); d.Add("Cancel", -1);
        list.MouseDoubleClick += (_, e) => { if (Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject) != null) d.DialogResult = true; };
        d.Loaded += (_, _) => { query.Focus(); _ = FillAsync(); }; d.Closed += (_, _) => { typing.Stop(); search.Cancel(); };
        return d.ShowDialog() == true ? list.SelectedItems.Cast<ListBoxItem>().Select(i => (MessageRow)i.Tag).ToList() : [];
    }
    static ListBoxItem View(MessageRow row, DateTimeOffset now)
    {
        var item = new MessageItem(row, now); string when = When.Short(row.Header.Date, now);
        var who = LabelText("", "Ink", 14, true); who.Bidi(item.Who); var subject = LabelText("", "Sub", 13); subject.Bidi(item.Subject);
        who.TextTrimming = subject.TextTrimming = TextTrimming.CharacterEllipsis;
        var date = LabelText(when, "Sub", 12); date.Margin = new(12, 0, 0, 0);
        var top = new DockPanel(); top.DockIn(date, Dock.Right); top.DockIn(who);
        var text = new StackPanel { Margin = new(10, 6, 10, 6) }; text.Children.Add(top); text.Children.Add(subject);
        return new ListBoxItem { Content = text, Tag = row, Style = (Style)Application.Current.FindResource("Suggestion") }.Named($"{item.Who}, {item.Subject}, {when}");
    }
}
