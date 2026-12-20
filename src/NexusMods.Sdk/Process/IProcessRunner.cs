using CliWrap;
using JetBrains.Annotations;

namespace NexusMods.Sdk;

/// <summary>
/// Process abstraction.
/// </summary>
[PublicAPI]
public interface IProcessRunner
{
    /// <summary>
    /// Runs a command.
    /// </summary>
    /// <remarks>
    /// This method exists immediately and doesn't wait for the process to exit.
    /// </remarks>
    void Run(Command command, bool logOutput = false);

    /// <summary>
    /// Runs a command.
    /// </summary>
    /// <returns>A task that completes when the spawned process exists.</returns>
    Task<CommandResult> RunAsync(Command command, bool logOutput = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a new process and waits for it to exit. The caller owns the
    /// process object and disposes it after reading the exit code.
    /// Cancellation stops only the process started by this call.
    /// </summary>
    /// <returns>A task that completes when the spawned process exits.</returns>
    Task RunAsync(System.Diagnostics.Process process, CancellationToken cancellationToken = default);
}
