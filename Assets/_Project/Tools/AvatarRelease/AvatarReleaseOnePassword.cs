using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

internal sealed class AvatarReleaseOnePassword : IAvatarReleaseCredentials
{
    private const string LocalReference = "UserSettings/AvatarRelease1Password.txt";
    private readonly string itemReference, vault, item, executable;
    private readonly TimeSpan timeout;

    internal AvatarReleaseOnePassword(string reference, string executable, TimeSpan timeout)
    {
        var match = Regex.Match(reference ?? "", @"\Aop://([a-zA-Z0-9_. -]+)/([a-zA-Z0-9_. -]+)\z");
        if (!match.Success || string.IsNullOrWhiteSpace(match.Groups[1].Value) || string.IsNullOrWhiteSpace(match.Groups[2].Value))
            throw new ArgumentException("Expected a 1Password item reference in the form op://vault/item. Use IDs for names containing special characters.");
        itemReference = reference;
        vault = match.Groups[1].Value;
        item = match.Groups[2].Value;
        this.executable = executable;
        this.timeout = timeout;
    }

    internal static AvatarReleaseOnePassword FromConfiguration()
    {
        var reference = Environment.GetEnvironmentVariable("VRC_RELEASE_1PASSWORD_ITEM");
        if (string.IsNullOrWhiteSpace(reference) && File.Exists(LocalReference))
            reference = File.ReadAllText(LocalReference).Trim();
        if (string.IsNullOrWhiteSpace(reference)) return null;
        return new AvatarReleaseOnePassword(reference, FindExecutable(), TimeSpan.FromMinutes(2));
    }

    private static string FindExecutable()
    {
        bool windows = Path.DirectorySeparatorChar == '\\';
        var knownDirectories = windows ? new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "1Password CLI")
        } : Array.Empty<string>();
        string paths = Environment.GetEnvironmentVariable("PATH") ?? "";
        // An already running Editor may predate a per-user winget install.
        if (windows) paths += Path.PathSeparator + Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User);
        foreach (var entry in knownDirectories.Concat(paths.Split(Path.PathSeparator)))
        {
            string directory = entry.Trim().Trim('"');
            if (!Path.IsPathRooted(directory)) continue;
            string candidate = Path.Combine(directory, windows ? "op.exe" : "op");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("Install 1Password CLI and make op available to the Unity Editor.");
    }

    public Task<string> ReadUsernameAsync() => ReadField("username");
    public Task<string> ReadPasswordAsync() => ReadField("password");
    private Task<string> ReadField(string field) =>
        RunAsync($"read --no-newline \"{itemReference}/{field}\"", field);

    public async Task<string> ReadTotpAsync()
    {
        // The primary OTP can have a localized or user-defined label. Request only its generated code.
        string output = await RunAsync($"item get --otp --vault \"{vault}\" -- \"{item}\"", "one-time code").ConfigureAwait(false);
        string code = output.TrimEnd('\r', '\n');
        if (!Regex.IsMatch(code, @"\A[0-9]{6}\z"))
            throw new InvalidOperationException("1Password did not return a six-digit VRChat one-time code.");
        return code;
    }

    private async Task<string> RunAsync(string arguments, string field)
    {
        var start = new ProcessStartInfo(executable, arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
        };
        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        process.Exited += (_, eventArgs) => exited.TrySetResult(true);
        try
        {
            process.Start();
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            var drained = Task.WhenAll(exited.Task, output, process.StandardError.BaseStream.CopyToAsync(Stream.Null));
            if (await Task.WhenAny(drained, Task.Delay(timeout)).ConfigureAwait(false) != drained)
            {
                if (!process.HasExited) process.Kill();
                throw new TimeoutException("1Password approval timed out. Retry when the desktop app is available.");
            }
            await drained.ConfigureAwait(false);
            if (process.ExitCode == 0 && output.Result.Length != 0) return output.Result;
        }
        catch (TimeoutException) { throw; }
        catch (Exception ex) when (ex is IOException || ex is System.ComponentModel.Win32Exception ||
                                   ex is InvalidOperationException)
        {
            // CLI diagnostics and redirected output may contain item data.
        }
        throw new InvalidOperationException($"1Password could not provide the {field}. Check CLI integration, unlock approval and the configured item.");
    }
}
