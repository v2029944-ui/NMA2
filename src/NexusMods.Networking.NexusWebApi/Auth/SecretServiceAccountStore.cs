using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NexusMods.Paths;
using NexusMods.Sdk.IO;

namespace NexusMods.Networking.NexusWebApi.Auth;

/// <summary>
/// The per-installation marker is an opaque keyring item id. No account data goes
/// in the marker, process arguments, environment, or diagnostics.
/// </summary>
internal sealed class SecretServiceAccountStore(AbsolutePath directory) : IAccountStore
{
    private const int Limit = 128 * 1024;
    private readonly AbsolutePath _marker = directory.Combine("Nexus.keyring");

    public bool CanPersist => SessionTool() is not null;

    private string? SessionTool()
    {
        if (!OperatingSystem.IsLinux() ||
            (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS")) &&
             string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")))) return null;
        return FindTool(_marker.FileSystem);
    }

    // Account data goes through stdin. Never search PATH or a user-supplied prefix.
    internal static string? FindTool(IFileSystem files)
    {
        const string standard = "/usr/bin/secret-tool";
        const string nix = "/run/current-system/sw/bin/secret-tool";
        const string flatpak = "/app/bin/secret-tool";
        if (files.FromUnsanitizedFullPath(standard).FileExists) return standard;
        if (files.FromUnsanitizedFullPath(nix).FileExists) return nix;
        return files.FromUnsanitizedFullPath("/.flatpak-info").FileExists &&
               files.FromUnsanitizedFullPath(flatpak).FileExists ? flatpak : null;
    }

    private string? ReadId()
    {
        if (!_marker.FileExists) return null;
        var id = Encoding.ASCII.GetString(LocalFiles.ReadBounded(_marker, 32));
        return Guid.TryParseExact(id, "N", out _) ? id : throw new InvalidDataException("Invalid keyring reference");
    }

    public AccountSecret? Read()
    {
        if (ReadId() is not { } id) return null;
        var buffer = new byte[Limit + 2];
        try
        {
            var count = Invoke("lookup", id, default, buffer);
            if (count == 0) return null;
            if (buffer[count - 1] == (byte)'\n') count--;
            if (count is < 1 or > Limit) throw new InvalidDataException();
            return AccountStorage.Decode(buffer.AsSpan(0, count));
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    public void Save(AccountSecret account)
    {
        var previous = ReadId();
        var id = previous ?? Guid.NewGuid().ToString("N");
        var input = JsonSerializer.SerializeToUtf8Bytes(account);
        try
        {
            if (input.Length > Limit) throw new InvalidDataException();
            Invoke("store", id, input, default);
            if (previous != null) return;
            try { LocalFiles.Replace(_marker, Encoding.ASCII.GetBytes(id)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Invoke("clear", id, default, default);
                throw;
            }
        }
        finally { CryptographicOperations.ZeroMemory(input); }
    }

    public void Forget()
    {
        if (ReadId() is not { } id) return;
        Invoke("clear", id, default, default);
        _marker.Delete();
    }

    // Called on a worker thread by NexusSession. The deadline covers both pipe
    // directions and any wait for a locked desktop keyring.
    private int Invoke(string operation, string id, ReadOnlySpan<byte> input, Span<byte> output)
    {
        var tool = SessionTool() ?? throw new PlatformNotSupportedException("Secret Service is unavailable");
        var start = new ProcessStartInfo(tool)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(operation);
        if (operation is "store") start.ArgumentList.Add("--label=NMA2 (Nexus Mods)");
        foreach (var argument in new[] { "application", "NMA2", "installation", id })
            start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        var reported = false;
        process.ErrorDataReceived += (_, line) =>
        {
            if (!string.IsNullOrEmpty(line.Data)) Volatile.Write(ref reported, true);
        };
        try
        {
            if (!process.Start()) throw new IOException("Cannot start desktop keyring");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var stop = deadline.Token.Register(static proc => Terminate((Process)proc!), process);
            try
            {
                process.BeginErrorReadLine();
                process.StandardInput.BaseStream.Write(input);
                process.StandardInput.Close();
                var count = process.StandardOutput.BaseStream.ReadAtLeast(output, output.Length, throwOnEndOfStream: false);
                if (!output.IsEmpty && count == output.Length) throw new InvalidDataException();
                process.WaitForExit();
                if (deadline.IsCancellationRequested) throw new IOException("Desktop keyring timed out");
                if (process.ExitCode == 0) return count;
                // An absent entry is normal if it was removed using the desktop keyring.
                if (operation is not "store" && process.ExitCode == 1 && count == 0 && !Volatile.Read(ref reported))
                    return 0;
                throw new IOException("Desktop keyring request failed");
            }
            finally { Terminate(process); }
        }
        catch (Win32Exception error)
        {
            throw new IOException("Cannot access the desktop keyring", error);
        }
    }

    private static void Terminate(Process process)
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
    }
}
