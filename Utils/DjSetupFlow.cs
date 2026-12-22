using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pickles_Playlist_Editor.Utils
{
    internal enum DjSetupAnswer { Yes, No, Acknowledged, Choose, Unanswered }

    internal sealed record DjSetupOutcome(bool Changed, IReadOnlyCollection<string> RenamedFrom)
    {
        public static DjSetupOutcome None { get; } = new(false, Array.Empty<string>());
    }

    internal sealed record DjChooseResult(bool AppliedChange, IReadOnlyList<string> RepointedMods, IReadOnlyCollection<string> RenamedFrom);

    /// <summary>What the prompt loop needs from the window; faked in tests.</summary>
    internal interface IDjSetupHost
    {
        IReadOnlySet<string> ReadDismissed();
        void RecordDismissed(IEnumerable<string> keys);
        DjSetupInput Snapshot(IReadOnlyCollection<string> extraOldPaths);
        bool StillCurrent(DjSetupInput input);
        bool Recheck(DjSetupIssue issue, DjSetupInput input);
        Task WaitPromptGateAsync(CancellationToken ct);
        Task WaitApplyGateAsync(CancellationToken ct);
        Task<DjSetupAnswer> ShowAsync(DjSetupIssue issue, CancellationToken ct);
        Task<bool> ApplyAsync(DjSetupIssue issue, CancellationToken ct);
        Task<DjChooseResult> ChooseAsync(DjSetupIssue issue, CancellationToken ct);
        Task<IReadOnlyList<DjSetupIssue>> ReevaluateAsync(DjSetupInput input, CancellationToken ct);
    }

    /// <summary>Asks about each issue in turn: a No is remembered, Esc stops, a Yes fixes and looks again.</summary>
    internal static class DjSetupFlow
    {
        public const int MaxRounds = 3;

        public static bool ShouldRecord(DjSetupAnswer answer) => answer is DjSetupAnswer.No or DjSetupAnswer.Acknowledged;

        public static async Task<DjSetupOutcome> RunAsync(DjSetupInput input, IReadOnlyList<DjSetupIssue> issues,
            IDjSetupHost host, CancellationToken ct)
        {
            bool changed = false;
            var renamed = new HashSet<string>(input.ExtraOldPaths, StringComparer.OrdinalIgnoreCase);
            var fromChoose = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            DjSetupOutcome Done() => new(changed, fromChoose.ToList());

            var queue = issues;
            for (int round = 1; ; round++)
            {
                bool again = false;
                foreach (var listed in queue)
                {
                    if (ct.IsCancellationRequested) return Done();
                    try { await host.WaitPromptGateAsync(ct); }
                    catch (OperationCanceledException) { return Done(); }

                    // Another run may have answered or fixed this while we waited.
                    var issue = listed.Without(host.ReadDismissed());
                    if (issue == null || !host.StillCurrent(input) || !host.Recheck(issue, input)) continue;

                    var answer = await host.ShowAsync(issue, ct);
                    if (ct.IsCancellationRequested) return Done();

                    if (ShouldRecord(answer))
                    {
                        host.RecordDismissed(issue.DismissKeys);
                        continue;
                    }
                    if (answer == DjSetupAnswer.Unanswered) return Done();

                    if (answer == DjSetupAnswer.Choose)
                    {
                        var chosen = await host.ChooseAsync(issue, ct);
                        if (!chosen.AppliedChange) return Done();
                        fromChoose.UnionWith(chosen.RenamedFrom);
                        renamed.UnionWith(chosen.RenamedFrom);
                        changed |= chosen.RenamedFrom.Count > 0;
                        var skipped = issue.Mods.Where(m => !chosen.RepointedMods.Contains(m.Folder, StringComparer.OrdinalIgnoreCase));
                        host.RecordDismissed(skipped.Select(m => m.DismissKey));
                        again = true;
                        break;
                    }

                    // Yes
                    try { await host.WaitApplyGateAsync(ct); }
                    catch (OperationCanceledException) { return Done(); }
                    if (!host.StillCurrent(input) || !host.Recheck(issue, input)) { again = true; break; }
                    bool ok = await host.ApplyAsync(issue, ct);
                    changed |= ok && issue.Kind is DjSetupIssueKind.ModHasNoSongs or DjSetupIssueKind.KeyNotUsedBySongs;
                    again = true;
                    break;
                }

                if (!again || round >= MaxRounds || ct.IsCancellationRequested) return Done();
                input = host.Snapshot(renamed);
                try { queue = await host.ReevaluateAsync(input, ct); }
                catch (OperationCanceledException) { return Done(); }
            }
        }
    }

    /// <summary>One token per check; a user-triggered check cancels every older one, prompts included.</summary>
    internal sealed class DjSetupRuns
    {
        private readonly object _lock = new();
        private readonly List<(int Seq, CancellationTokenSource Cts)> _runs = new();
        private readonly HashSet<int> _cancelling = new();
        private readonly List<CancellationTokenSource> _disposeLater = new();
        private int _seq;

        public (int Seq, CancellationToken Token) Start(bool userTriggered, CancellationToken closing)
        {
            List<(int Seq, CancellationTokenSource Cts)> older;
            int seq;
            CancellationTokenSource mine;
            lock (_lock)
            {
                older = userTriggered ? _runs.ToList() : new();
                foreach (var r in older) _cancelling.Add(r.Seq);
                mine = CancellationTokenSource.CreateLinkedTokenSource(closing);
                seq = ++_seq;
                _runs.Add((seq, mine));
            }

            // Outside the lock: a cancelled run can finish inline here and call End.
            try
            {
                foreach (var (_, cts) in older)
                {
                    try { cts.Cancel(); }
                    catch (ObjectDisposedException) { }
                    catch (Exception ex) { Logger.LogWarn("DJ setup: cancelling an older check failed: {Error}", ex.Message); }
                }
            }
            finally
            {
                lock (_lock)
                {
                    foreach (var r in older) _cancelling.Remove(r.Seq);
                    foreach (var cts in _disposeLater) cts.Dispose();
                    _disposeLater.Clear();
                }
            }
            return (seq, mine.Token);
        }

        public void End(int seq)
        {
            lock (_lock)
            {
                foreach (var (s, cts) in _runs.Where(r => r.Seq == seq))
                {
                    if (_cancelling.Contains(s)) _disposeLater.Add(cts); // still being cancelled
                    else cts.Dispose();
                }
                _runs.RemoveAll(r => r.Seq == seq);
            }
        }
    }
}
