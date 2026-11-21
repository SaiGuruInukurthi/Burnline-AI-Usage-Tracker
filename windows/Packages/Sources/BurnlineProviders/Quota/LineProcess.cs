//
//  LineProcess.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace BurnlineProviders.Quota;

/// <summary>
/// A child process spoken to one line of JSON at a time, as the Codex
/// app-server and Claude Code's stream-json mode both are.
/// </summary>
public interface ILineProcess : IDisposable
{
    void Send(string line);

    /// <summary>
    /// Reads the next line, or null when the process has ended and no more
    /// will come. Throws <see cref="TimeoutException"/> when no line
    /// arrives in time; a later read continues where this one gave up,
    /// without losing a line.
    /// </summary>
    Task<string?> ReadLineAsync(TimeSpan timeout);

    void Terminate();
}

/// <summary>Starts processes, so tests can supply scripted ones.</summary>
public interface IProcessLauncher
{
    ILineProcess Launch(string executablePath, string arguments, string workingDirectory);
}

/// <summary>
/// Waits for a line <paramref name="matching"/> accepts, skipping every
/// other, for at most <paramref name="timeoutSeconds"/>. Null when the
/// process ends first; <see cref="TimeoutException"/> when time runs out.
/// </summary>
public static class LineProcessSeam
{
    public static async Task<string?> FirstLineAsync(
        ILineProcess process, double timeoutSeconds, Func<string, bool> matching)
    {
        while (true)
        {
            string? line = await process.ReadLineAsync(TimeSpan.FromSeconds(timeoutSeconds));
            if (line is null) return null;
            if (matching(line)) return line;
        }
    }
}

/// <summary>
/// Runs real processes. Standard error is drained and discarded: it can
/// carry anything the tool chooses to print, and none of it is needed.
/// </summary>
public sealed class SystemProcessLauncher : IProcessLauncher
{
    public ILineProcess Launch(string executablePath, string arguments, string workingDirectory) =>
        new RunningProcess(executablePath, arguments, workingDirectory);
}

/// <summary>
/// The real child process: one redirected stdin, stdout lines pushed onto a
/// channel, and a terminate that closes its input and then kills the tree,
/// so neither the tool nor a stdout-holding helper outlives the read.
/// </summary>
public sealed class RunningProcess : ILineProcess
{
    private readonly Process process;
    private readonly StreamWriter input;
    private readonly System.Threading.Channels.Channel<string> lines =
        System.Threading.Channels.Channel.CreateUnbounded<string>(
            new System.Threading.Channels.UnboundedChannelOptions { SingleReader = true });
    private Task<string>? pendingRead;

    /// <summary>How long a terminate waits before killing, in milliseconds.</summary>
    public const int KillGraceMilliseconds = 2_000;

    public RunningProcess(string executablePath, string arguments, string workingDirectory)
    {
        // A batch shim cannot be started directly on Windows; it is run
        // through the command interpreter, which passes its standard
        // streams through to the real tool behind it.
        string fileName = executablePath;
        if (Path.GetExtension(executablePath).Equals(".cmd", StringComparison.OrdinalIgnoreCase)
            || Path.GetExtension(executablePath).Equals(".bat", StringComparison.OrdinalIgnoreCase))
        {
            fileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            arguments = "/d /s /c \"\"" + executablePath + "\" " + arguments + "\"";
        }
        var info = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            // Without the BOM: a stream opened with the default UTF-8
            // encoding writes one, and the tool's JSON parser quietly drops
            // the first line it prefixes.
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        info.Environment["PATH"] = AugmentedPath(executablePath, info.Environment);
        process = new Process { StartInfo = info };
        process.Start();
        input = process.StandardInput;

        var output = process.StandardOutput;
        var pump = Task.Run(async () =>
        {
            try
            {
                while (await output.ReadLineAsync() is string line)
                    lines.Writer.TryWrite(line);
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                lines.Writer.TryComplete();
            }
        });

        // Standard error is never surfaced; it is only drained so a chatty
        // child cannot block on a pipe nobody reads.
        var error = process.StandardError;
        _ = Task.Run(async () =>
        {
            try { while (await error.ReadLineAsync() is not null) { } }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        });
    }

    public void Send(string line)
    {
        input.WriteLine(line);
        input.Flush();
    }

    public async Task<string?> ReadLineAsync(TimeSpan timeout)
    {
        Task<string> read = pendingRead ??= lines.Reader.ReadAsync().AsTask();
        if (await Task.WhenAny(read, Task.Delay(timeout)) != read) throw new TimeoutException();
        pendingRead = null;
        try
        {
            return await read;
        }
        catch (System.Threading.Channels.ChannelClosedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Closes its input and asks it to stop, then kills its tree after the
    /// grace period: neither the tool nor a helper holding its output may
    /// outlive the read. A process tree on Windows has no group to signal,
    /// so the kill targets the tree the process owns.
    /// </summary>
    public void Terminate()
    {
        try { input.Close(); }
        catch (ObjectDisposedException) { }
        if (!process.WaitForExit(KillGraceMilliseconds))
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        }
    }

    public void Dispose()
    {
        Terminate();
        process.Dispose();
    }

    /// <summary>
    /// The user's environment, with the tool's own directory and the usual
    /// install locations on PATH: a GUI app inherits a sparse environment,
    /// and a tool may start helpers by name.
    /// </summary>
    private static string AugmentedPath(string executablePath, System.Collections.Generic.IDictionary<string, string?> environment)
    {
        var directories = new List<string> { Path.GetDirectoryName(executablePath) ?? "" };
        directories.AddRange(ExecutableLocator.CommonDirectoryNames);
        if (environment.TryGetValue("PATH", out var path) && !string.IsNullOrEmpty(path))
            directories.AddRange(path.Split(';', StringSplitOptions.RemoveEmptyEntries));
        return string.Join(";", directories.Where(directory => directory.Length > 0).Distinct());
    }
}
