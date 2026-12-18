using Aktop.Readers;
using Xunit;

namespace Aktop.Tests;

internal static class LiveProcessCommandLine
{
    public static void Check(ITestOutputHelper output, int systemPid)
    {
        var reader = ReaderSet.Select().Processes;
        var current = Assert.IsType<ProcessCounters>(
            Read(reader, Environment.ProcessId, includeCommandLine: true));
        Assert.False(string.IsNullOrWhiteSpace(current.CommandLine));
        Assert.Null(Read(reader, Environment.ProcessId, includeCommandLine: false)?.CommandLine);

        foreach (var pid in reader.ListProcesses().Where(pid => pid != Environment.ProcessId).Prepend(systemPid).Distinct())
        {
            if (Read(reader, pid, includeCommandLine: false) is not { } other)
                continue;

            // Windows normally omits the owner of PID 4, which runs as SYSTEM.
            var owner = other.Owner ?? (OperatingSystem.IsWindows() && pid == 4 ? @"NT AUTHORITY\SYSTEM" : null);
            if (owner is null || string.Equals(owner, current.Owner, StringComparison.OrdinalIgnoreCase))
                continue;

            other = Read(reader, pid, includeCommandLine: true);
            if (other is null)
                continue;

            output.WriteLine($"PID {pid} ({owner}), command line readable = {other.CommandLine is not null}.");
            return;
        }

        output.WriteLine("No running process with a different identifiable owner was found.");
    }

    private static ProcessCounters? Read(IProcessReader reader, int pid, bool includeCommandLine) =>
        reader.ReadProcess(pid, includeCommandLine) switch
        {
            ProcessCounters reading => reading,
            Gone => null
        };
}
