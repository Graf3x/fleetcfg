namespace Fleetcfg;

// All calls run under the scheduler's existing lock. The single child is the
// candidate itself. State written by that child must be reloaded by the parent.
internal static class ReleaseTrial
{
    private const int StrikeLimit = 3;

    private static string Installed(HostContext host, string name) =>
        Path.Combine(host.StateDir, "bin", name + (OperatingSystem.IsWindows() ? ".exe" : ""));

    internal static int Activate(HostContext host, State state, StagedRelease staged, Snapshot snapshot, TimeSpan timeout)
    {
        string current = Installed(host, "fleetcfg");
        var beforeSwap = StateStore.Clone(state);
        state.TrialVersion = staged.Version;
        state.TrialPending = true;
        state.BinaryStrikes = 1; // If the judge and child both die, the interrupted trial counts once.
        state.RunNote = $"trial:{staged.Version}";
        StateStore.Save(host, state);

        try { Swap(current, Installed(host, "fleetcfg.prev"), staged.Path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StateStore.Save(host, beforeSwap);
            throw;
        }
        int code = BoundedProcess.Run(current, ["run", "--trial", "--from-dir", snapshot.Directory], timeout);
        state = StateStore.Load(host);
        if (ExitCodes.IsBinaryFailure(code))
            Revert(host, state, $"trial exited {code}");
        else
        {
            state.TrialPending = false;
            state.BinaryStrikes = 0;
            state.RunNote = code == 0 ? $"updated:{staged.Version}" : $"updated:{staged.Version}; trial exited {code}: {state.RunNote}";
            StateStore.Save(host, state);
        }
        return code;
    }

    internal static void Swap(string current, string previous, string candidate)
    {
        string backup = previous + ".older";
        bool hadPrevious = File.Exists(previous);
        if (hadPrevious) File.Move(previous, backup, overwrite: true);
        try
        {
            File.Move(current, previous);
            try { File.Move(candidate, current); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (hadPrevious) File.Move(previous, current);
                else CopyPrevious(previous, current);
                throw;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (hadPrevious && File.Exists(current)) File.Move(backup, previous, overwrite: true);
            throw;
        }
        // The new current and previous are now committed. A sharing violation can defer cleanup one update.
        if (hadPrevious)
        {
            try { File.Delete(backup); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static bool BeginAttempt(HostContext host, State state)
    {
        if (state.TrialVersion is null) return true; // Existing M2 installations have no trial state.
        if (state.TrialVersion != BuildInfo.Version)
        {
            // Bootstrap repair, manual reinstall, or interruption before activation.
            ClearTrial(state);
            StateStore.Save(host, state);
            return true;
        }
        if (state.BinaryStrikes >= StrikeLimit)
        {
            Revert(host, state, "three binary failures");
            return false;
        }
        state.TrialPending = false;
        // Count provisionally before work: a killed process never executes its completion path.
        state.BinaryStrikes++;
        StateStore.Save(host, state);
        return true;
    }

    internal static void FinishAttempt(HostContext host, int exitCode)
    {
        State state = StateStore.Load(host);
        if (state.TrialVersion != BuildInfo.Version) return; // A new candidate took over during this run.
        if (ExitCodes.IsBinaryFailure(exitCode))
        {
            if (state.BinaryStrikes >= StrikeLimit) Revert(host, state, "three binary failures");
            return; // This attempt was already counted at entry.
        }
        state.BinaryStrikes = 0;
        StateStore.Save(host, state);
    }

    private static void Revert(HostContext host, State state, string reason)
    {
        string current = Installed(host, "fleetcfg");
        string previous = Installed(host, "fleetcfg.prev");
        string retired = Installed(host, "fleetcfg.retired");
        state.FailedPin = state.TrialVersion;
        state.BinaryStrikes = StrikeLimit; // Retry restoration if the disk operation is interrupted.
        state.RunNote = $"update-failed:{state.FailedPin}: {reason}";
        StateStore.Save(host, state);

        // Neither overwrite the running .exe nor remove .prev. The latter may
        // still be the live judge, and is also the installer's repair source.
        File.Move(current, retired, overwrite: true);
        try { CopyPrevious(previous, current); }
        catch (IOException) { File.Move(retired, current); throw; }
        catch (UnauthorizedAccessException) { File.Move(retired, current); throw; }
        ClearTrial(state);
        StateStore.Save(host, state);
        // A self-reverting Windows process can still be mapped from retired.
        // Leave this single fixed slot for the next rollback to replace.
    }

    private static void CopyPrevious(string previous, string current)
    {
        var restore = current + ".restore";
        File.Delete(restore); // A previous restore may have stopped after copying a read-only executable.
        File.Copy(previous, restore);
        File.Move(restore, current);
    }

    private static void ClearTrial(State state)
    {
        state.TrialPending = false;
        state.TrialVersion = null;
        state.BinaryStrikes = 0;
    }
}
