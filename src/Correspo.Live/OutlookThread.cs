using System.Runtime.InteropServices;

namespace Correspo.Live;

/// <summary>Visible work is what someone is looking at. Background work is syncing and polling.</summary>
internal enum Lane { Visible, Normal, Background }

/// <summary>
/// The single STA thread that owns every Outlook object. Outlook is single-threaded, so work is queued in short units.
/// The newest visible request goes first, because someone moving quickly through a list only wants the last one.
/// </summary>
internal sealed class OutlookThread : IAsyncDisposable
{
    static readonly TimeSpan Fair = TimeSpan.FromSeconds(1.5);

    readonly TimeProvider clock;
    readonly Lock gate = new();
    readonly LinkedList<Job>[] lanes = [new(), new(), new()];
    readonly AutoResetEvent signal = new(false);
    readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Action farewell;
    volatile bool stopping;

    /// <param name="farewell">Runs on the thread as its last act, to release what it owns.</param>
    public OutlookThread(TimeProvider clock, Action farewell)
    {
        this.clock = clock;
        this.farewell = farewell;
        var thread = new Thread(Loop) { IsBackground = true, Name = "Correspo Outlook" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>True while someone waits for something more urgent than syncing. Long units check it and stop early.</summary>
    public bool Urgent { get { lock (gate) return lanes[0].Any(j => !j.Done) || lanes[1].Any(j => !j.Done); } }

    public Task<T> RunAsync<T>(Lane lane, Func<CancellationToken, T> work, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested) return Task.FromCanceled<T>(cancel);
        var job = new Job<T>(work, cancel, clock.GetTimestamp());
        lock (gate)
        {
            if (stopping) return Task.FromException<T>(new ObjectDisposedException(nameof(OutlookProvider)));
            lanes[(int)lane].AddLast(job);
            signal.Set();
        }
        return job.Task;
    }

    void Loop()
    {
        BusyFilter.Register(() => stopping);
        try
        {
            while (true)
            {
                Job? job;
                lock (gate)
                {
                    if (stopping) break;
                    job = Next();
                }
                if (job != null) job.Run();
                else signal.WaitOne(); // an STA wait keeps COM's own messages flowing
            }
        }
        finally
        {
            try { farewell(); } catch (Exception e) when (e is COMException or InvalidComObjectException) { }
            BusyFilter.Unregister();
            Job[] left;
            lock (gate) { left = lanes.SelectMany(l => l).ToArray(); foreach (var lane in lanes) lane.Clear(); }
            foreach (var job in left) job.Abandon();
            finished.TrySetResult();
        }
    }

    Job? Next()
    {
        foreach (var lane in lanes)
            for (var node = lane.First; node != null;)
            {
                var next = node.Next;
                if (node.Value.Done) lane.Remove(node);
                node = next;
            }
        // A steady stream of urgent work must not starve syncing altogether.
        if (lanes[2].First is { } waiting && clock.GetElapsedTime(waiting.Value.Queued) > Fair) return Take(lanes[2], waiting);
        if (lanes[0].Last is { } newest) return Take(lanes[0], newest);
        if (lanes[1].First is { } normal) return Take(lanes[1], normal);
        return lanes[2].First is { } idle ? Take(lanes[2], idle) : null;
    }
    static Job Take(LinkedList<Job> lane, LinkedListNode<Job> node) { lane.Remove(node); return node.Value; }

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (stopping) return;
            stopping = true;
            signal.Set();
        }
        // A call Outlook never answers can't be interrupted. The thread is a background one, so it can't keep the process alive.
        if (await Task.WhenAny(finished.Task, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false) == finished.Task) signal.Dispose();
    }

    abstract class Job(long queued)
    {
        public long Queued { get; } = queued;
        public abstract bool Done { get; }
        public abstract void Run();
        public abstract void Abandon();
    }

    sealed class Job<T> : Job
    {
        readonly Func<CancellationToken, T> work;
        readonly CancellationToken cancel;
        readonly TaskCompletionSource<T> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly CancellationTokenRegistration registration;

        public Job(Func<CancellationToken, T> work, CancellationToken cancel, long queued) : base(queued)
        {
            (this.work, this.cancel) = (work, cancel);
            // The caller is released at once, even while a COM call it started is still running.
            registration = cancel.UnsafeRegister(static (state, token) => ((TaskCompletionSource<T>)state!).TrySetCanceled(token), result);
        }
        public Task<T> Task => result.Task;
        public override bool Done => result.Task.IsCompleted;
        public override void Run()
        {
            if (Done) return;
            try { result.TrySetResult(work(cancel)); }
            catch (OperationCanceledException) { result.TrySetCanceled(cancel); }
            catch (Exception e) { result.TrySetException(e); }
            finally { registration.Dispose(); }
        }
        public override void Abandon()
        {
            result.TrySetException(new ObjectDisposedException(nameof(OutlookProvider)));
            registration.Dispose();
        }
    }
}

[ComImport, Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOleMessageFilter
{
    [PreserveSig] int HandleInComingCall(int callType, IntPtr caller, int ticks, IntPtr info);
    [PreserveSig] int RetryRejectedCall(IntPtr callee, int ticks, int rejectType);
    [PreserveSig] int MessagePending(IntPtr callee, int ticks, int pendingType);
}

/// <summary>Waits politely while Outlook is busy, for example with a dialog open, and gives up after a while.</summary>
internal sealed class BusyFilter(Func<bool> stopping) : IOleMessageFilter
{
    public const int Patience = 20_000;
    [DllImport("ole32.dll", ExactSpelling = true)]
    static extern int CoRegisterMessageFilter(IOleMessageFilter? filter, out IOleMessageFilter? previous);

    public static void Register(Func<bool> stopping) => CoRegisterMessageFilter(new BusyFilter(stopping), out _);
    public static void Unregister() => CoRegisterMessageFilter(null, out _);

    public int HandleInComingCall(int callType, IntPtr caller, int ticks, IntPtr info) => 0; // handled
    public int RetryRejectedCall(IntPtr callee, int ticks, int rejectType) => ticks < Patience && !stopping() ? 200 : -1;
    public int MessagePending(IntPtr callee, int ticks, int pendingType) => 2; // keep waiting, default processing
}
