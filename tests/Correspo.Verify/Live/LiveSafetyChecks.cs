using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Correspo.Live;

namespace Correspo.Verify;

/// <summary>The bridge to a real mailbox must be unable to change it. These checks read its source, its compiled form and its behaviour.</summary>
public sealed class LiveSafetyChecks : IChecks
{
    public string Area => "Live safety";
    public int Minimum => 16;
    public int Order => 10;

    static readonly string[] Forbidden =
    [
        "Save", "SaveAs", "Send", "SendUsingAccount", "Move", "MoveTo", "Copy", "CopyTo", "Delete", "Display", "PrintOut", "Reply", "ReplyAll", "Forward", "Respond", "MarkAsTask", "ClearTaskFlag",
        "CreateItem", "CreateItemFromTemplate", "OpenSharedItem", "CreateRecipient", "AddStore", "AddStoreEx", "RemoveStore", "Quit", "Logon", "Logoff", "SetProperty", "SetProperties", "DeleteProperty", "DeleteProperties",
        "GetInspector", "GetExplorer", "ActiveExplorer", "ActiveInspector", "Explorers", "Inspectors", "Close", "Submit", "SendAndReceive", "ShowCategoriesDialog", "PickFolder", "GetAssociatedAppointment",
        "EmptyFolder", "ExecuteMso", "Execute", "ExecuteRule", "GetRules", "UserProperties", "ItemProperties", "CoCreateInstance", "GetTypeFromProgID", "CreateInstance", "PutDispProperty", "PutRefDispProperty", "SetField", "SetValue"
    ];

    static string SourceFolder([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "src", "Correspo.Live"));

    /// <summary>Uses of a forbidden name as a whole word. Removing the module's own private temporary folder is the only exception.</summary>
    static string[] Offences(string source)
    {
        source = source.Replace("Directory.Delete(folder, true)", "");
        return Forbidden.Where(name => Regex.IsMatch(source, $@"\b{name}\b")).ToArray();
    }

    public async Task RunAsync(Suite suite)
    {
        var files = Directory.GetFiles(SourceFolder(), "*.cs", SearchOption.TopDirectoryOnly).ToDictionary(f => Path.GetFileName(f)!, File.ReadAllText);
        suite.Check(files.Count >= 8 && files.ContainsKey("Reads.cs"), "the scan sees the module's source", files.Count.ToString());
        var found = files.SelectMany(f => Offences(f.Value).Select(name => f.Key + ": " + name)).ToArray();
        suite.Check(found.Length == 0, "no forbidden member name appears in the source", string.Join(", ", found));
        suite.Check(Offences("item.Save(); x").SequenceEqual(["Save"]) && Offences("io.Call(item, \"Move\", target)").SequenceEqual(["Move"]) && Offences("SaveContactAsync moved").Length == 0, "the scan itself catches a planted offence");

        var late = files.Where(f => f.Key != "Reads.cs" && Regex.IsMatch(f.Value, @"\b(InvokeMember|BindingFlags|GetActiveObject|SaveAsFile|IDispatch)\b|\bdynamic\b")).Select(f => f.Key).ToArray();
        suite.Check(late.Length == 0, "only the gateway makes late-bound calls", string.Join(", ", late));
        var flags = Regex.Matches(files["Reads.cs"], @"BindingFlags\.(\w+)").Select(m => m.Groups[1].Value).Distinct().Order().ToArray();
        suite.Check(flags.SequenceEqual(["GetProperty", "InvokeMethod"]), "the gateway can fetch and call but never assign", string.Join(", ", flags));
        var leaks = files.Where(f => Regex.IsMatch(f.Value, @"\b(Console|Debug|Trace|HttpClient|Socket|StreamWriter|ILogger)\b|File\.(Write|Append|Create|Open)|Process\.Start")).Select(f => f.Key).ToArray();
        suite.Check(leaks.Length == 0, "nothing is logged, sent out, written or launched", string.Join(", ", leaks));

        var strings = CompiledStrings();
        suite.Check(strings.Contains("GetItemFromID") && !strings.Overlaps(Forbidden), "the compiled module contains no forbidden name either", string.Join(", ", strings.Intersect(Forbidden)));

        var target = new Tripwire();
        int refused = 0;
        using (var io = new Reads())
            foreach (var name in Forbidden.Append("SaveAsFile").Append("Add"))
            {
                try { io.Call(target, name); } catch (InvalidOperationException) { refused++; }
                try { io.Get(target, name); } catch (InvalidOperationException) { refused++; }
            }
        suite.Check(refused == (Forbidden.Length + 2) * 2 && target.Touched == 0, "the gateway refuses every forbidden member before Outlook hears of it", $"{refused} refused, {target.Touched} reached the target");

        var world = new FakeWorld();
        await using var provider = world.Provider();
        IDirectory directory = provider;
        var key = new MessageKey("box", "00");
        await suite.Until(() => provider.Connection == Connection.Online, "the fake Outlook");
        int before = world.Wire.Calls;
        async Task<bool> ReadOnly(Func<Task> act) { try { await act(); return false; } catch (MailException e) { return e.Error == MailError.ReadOnly; } }
        var submission = new Submission("box", "t", new("", "omar@meridian.example"), [], [], [], [], "<x@meridian.example>");
        suite.Check(await ReadOnly(() => provider.ApplyAsync(new MailChange.SetUnread([key], false), default)) && await ReadOnly(() => provider.ApplyAsync(new MailChange.Purge([key]), default))
            && await ReadOnly(() => provider.ApplyAsync(new MailChange.Move([key], "f"), default)), "changes are refused as read only");
        suite.Check(await ReadOnly(() => provider.CreateFolderAsync("box", null, "New", default)), "creating a folder is refused");
        suite.Check(await ReadOnly(() => provider.RenameFolderAsync("box", "f", "New", default)) && await ReadOnly(() => provider.DeleteFolderAsync("box", "f", default)), "renaming or deleting a folder is refused");
        suite.Check(await ReadOnly(() => provider.SubmitAsync(submission, default)) && await ReadOnly(() => provider.SubmissionAsync("box", "t", default)) && await ReadOnly(() => provider.CancelDeferredAsync("box", "t", default)), "sending is refused");
        suite.Check(await ReadOnly(() => directory.SaveContactAsync("box", new(new("A", "a@cove.example")), default)) && await ReadOnly(() => directory.DeleteContactAsync("box", "1", default)), "contact changes are refused");
        suite.Equal(before, world.Wire.Calls, "refused writes never reach Outlook");
        suite.Check(provider.Info is { Live: true, Capabilities: Capability.Read, Limitation.Length: > 20 } && !provider.Info.Can(Capability.Send), "the provider declares itself live and read only");

        var check = OutlookProvider.Check();
        suite.Check(check.Message.EndsWith('.') && (!check.Running || check.Installed) && check.Running == OutlookProvider.IsRunning(), "availability is one consistent sentence");
    }

    static HashSet<string> CompiledStrings()
    {
        using var file = File.OpenRead(typeof(OutlookProvider).Assembly.Location);
        using var image = new PEReader(file);
        var metadata = image.GetMetadataReader();
        var strings = new HashSet<string>();
        for (var handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = metadata.GetNextHandle(handle)) strings.Add(metadata.GetUserString(handle));
        return strings;
    }

    public sealed class Tripwire
    {
        public int Touched;
        public void Save() => Touched++;
        public void Send() => Touched++;
        public object Delete => Touched++;
        public object Add() => Touched++;
    }
}
