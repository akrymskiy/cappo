using System.Runtime.InteropServices;

namespace CapPo.Core.Network;

/// <summary>
/// Whether Windows' own DNS (encrypted, when it's set up that way) gets answers on the current network: the way every
/// app looks names up, unlike the sign-in window, which uses the network's DNS. Behind a plan that lets only some apps
/// through (messaging on a flight), this tells whether those apps can look names up at all.
/// </summary>
public static partial class WindowsDnsCheck
{
    /// <summary>The name asked for: Windows' own connectivity check asks for it too.</summary>
    public const string Name = "www.msftconnecttest.com";

    private const ushort TypeA = 1;
    private const uint BypassCache = 0x8; // DNS_QUERY_BYPASS_CACHE: ask the servers, not Windows' cache
    private const int NameError = 9003; // DNS_ERROR_RCODE_NAME_ERROR: no such name, which is an answer too
    private const int NoRecords = 9501; // DNS_INFO_NO_RECORDS: likewise
    private const int FreeRecordList = 1;

    // One query at a time: one that hangs (the call has no timeout of its own) mustn't pile up more.
    private static int s_running;

    /// <returns>True when an answer came back within <paramref name="timeout"/>; false when none did, or one is still
    /// pending from before.</returns>
    public static async Task<bool> GetsThroughAsync(TimeSpan timeout)
    {
        if (Interlocked.Exchange(ref s_running, 1) == 1)
            return false;
        var query = Task.Run(() =>
        {
            try
            {
                return Query(Name);
            }
            finally
            {
                Volatile.Write(ref s_running, 0);
            }
        });
        return await Task.WhenAny(query, Task.Delay(timeout)).ConfigureAwait(false) == query && await query.ConfigureAwait(false);
    }

    /// <summary>
    /// Right after a sign-in: does Windows' DNS answer within <paramref name="patience"/>? Asks afresh every
    /// <paramref name="every"/> (encrypted DNS can take a moment once a portal lets go), without waiting on a query
    /// stuck from before, and counts any of them answering, even late. False only when none answered in time.
    /// </summary>
    public static Task<bool> AnswersWithinAsync(TimeSpan patience, TimeSpan every) =>
        AnswersWithinAsync(patience, every, static () => Query(Name));

    internal static async Task<bool> AnswersWithinAsync(TimeSpan patience, TimeSpan every, Func<bool> query)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var queries = new List<Task<bool>>();
        var nextAsk = TimeSpan.Zero;
        while (true)
        {
            if (clock.Elapsed >= nextAsk && nextAsk < patience)
            {
                queries.Add(Task.Run(query));
                nextAsk += every;
            }
            if (queries.Any(static q => q.IsCompletedSuccessfully && q.Result))
                return true;
            var left = patience - clock.Elapsed;
            if (left <= TimeSpan.Zero)
                return false;
            // Wake for the next question, the end, or any pending query finishing, whichever comes first.
            var wake = nextAsk < patience && nextAsk - clock.Elapsed < left ? nextAsk - clock.Elapsed : left;
            var delay = Task.Delay(wake > TimeSpan.Zero ? wake : TimeSpan.Zero);
            var pending = queries.Where(static q => !q.IsCompleted).ToList();
            await (pending.Count > 0 ? Task.WhenAny(Task.WhenAny(pending), delay) : delay).ConfigureAwait(false);
        }
    }

    private static bool Query(string name)
    {
        try
        {
            var status = DnsQuery_W(name, TypeA, BypassCache, 0, out var records, 0);
            if (records != 0)
                DnsFree(records, FreeRecordList);
            return status is 0 or NameError or NoRecords;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [LibraryImport("dnsapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DnsQuery_W(string name, ushort type, uint options, nint extra, out nint records, nint reserved);

    [LibraryImport("dnsapi.dll")]
    private static partial void DnsFree(nint data, int freeType);
}
