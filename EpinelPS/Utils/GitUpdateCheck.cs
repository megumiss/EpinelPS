using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace EpinelPS.Utils;

public class GitUpdateCheck
{
    private const string ReleaseRepository = "megumiss/EpinelPS";
    private const string ReleaseApi = "https://api.github.com/repos/" + ReleaseRepository;
    private const string WindowsAssetName = "epinelps-windows-x64.zip";

    public static string GitCommit;

    static GitUpdateCheck()
    {
        GitCommit = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "<Unknown>";
        int index = GitCommit.IndexOf("+");
        if (index != -1) GitCommit = GitCommit.Substring(index + 1);
        else GitCommit = "<Unknown>";
    }

    public static async Task CheckForUpdates()
    {
        // This fork currently publishes only Windows x64 releases. Do not fall back to upstream.
        if (Debugger.IsAttached || !OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return;

        using var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("EpinelPS");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        var update = await FindWindowsUpdateAsync(client, GitCommit);
        if (update is null)
            return;

        Console.WriteLine($"An update is available from {ReleaseRepository}: {update.Tag}");
        Console.WriteLine("Current Git commit: " + GitCommit);
        Console.WriteLine("Latest Git commit: " + update.Commit);
        Console.WriteLine("Continue (Y/N)?");
        if (!string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase))
            return;

        string baseDirectory = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
        string filePath = Path.Combine(baseDirectory, "Server.zip");
        string extractPath = Path.Combine(baseDirectory, "Server_Update");
        Console.WriteLine("Downloading...");
        await DownloadUpdateAsync(client, update, filePath);
        Console.WriteLine("Wrote file to " + filePath);

        if (Directory.Exists(extractPath))
        {
            if ((File.GetAttributes(extractPath) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The update directory must not be a link.");
            Directory.Delete(extractPath, recursive: true);
        }

        Console.WriteLine("Extracting...");
        ZipFile.ExtractToDirectory(filePath, extractPath);
        File.Delete(filePath);
        if (!File.Exists(Path.Combine(extractPath, "EpinelPS.exe")))
            throw new InvalidDataException("The release archive is missing EpinelPS.exe.");

        // Keep the active installation's data and certificate chain, like a Hub package update.
        foreach (string name in new[] { "db.json", "serverselectorsettings.json", "gamecommon.json", "myCA.pem", "myCA.pfx", "site.pfx" })
        {
            if (File.Exists(Path.Combine(baseDirectory, name)))
                File.Delete(Path.Combine(extractPath, name));
        }

        Console.WriteLine("Writing... EpinelPS will be restarted automatically.");
        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c timeout /t 2 && xcopy \"{extractPath}\" \"{AppDomain.CurrentDomain.BaseDirectory}\" /Y /E && start \"\" \"{Environment.ProcessPath}\"",
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        });
        Environment.Exit(0);
    }

    internal static async Task<WindowsUpdate?> FindWindowsUpdateAsync(HttpClient client, string installedCommit)
    {
        if (!IsHex(installedCommit, 40))
            return null;

        using var response = await client.GetAsync(ReleaseApi + "/releases/latest");
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        var release = await response.Content.ReadFromJsonAsync<GitHubRelease>();
        // windows-release.yml supplies the full build SHA as the release target.
        if (release is null || string.IsNullOrWhiteSpace(release.Tag) || !IsHex(release.Commit, 40) ||
            string.Equals(release.Commit, installedCommit, StringComparison.OrdinalIgnoreCase))
            return null;

        var asset = release.Assets?.FirstOrDefault(asset => asset.Name == WindowsAssetName);
        // Pin the download to the same release we compared, even if "latest" changes afterward.
        string expectedUrl = $"https://github.com/{ReleaseRepository}/releases/download/{Uri.EscapeDataString(release.Tag)}/{WindowsAssetName}";
        const string digestPrefix = "sha256:";
        if (asset is null || asset.DownloadUrl != expectedUrl || asset.Size <= 0 ||
            asset.Digest is null || !asset.Digest.StartsWith(digestPrefix, StringComparison.OrdinalIgnoreCase) ||
            !IsHex(asset.Digest[digestPrefix.Length..], 64))
            return null;

        using var comparisonResponse = await client.GetAsync($"{ReleaseApi}/compare/{installedCommit}...{release.Commit}");
        if (comparisonResponse.StatusCode == HttpStatusCode.NotFound)
            return null; // A local commit may not be published on GitHub yet.
        comparisonResponse.EnsureSuccessStatusCode();
        var comparison = await comparisonResponse.Content.ReadFromJsonAsync<GitHubComparison>();
        // A differing SHA alone doesn't mean the release is newer (e.g. unreleased fork builds).
        return comparison?.Status == "ahead"
            ? new WindowsUpdate(release.Tag, release.Commit!, expectedUrl, asset.Size, asset.Digest[digestPrefix.Length..])
            : null;
    }

    private static async Task DownloadUpdateAsync(HttpClient client, WindowsUpdate update, string filePath)
    {
        if (File.Exists(filePath) && (File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The update archive must not be a link.");
        using var response = await client.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        await using (var file = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
        await using (var download = await response.Content.ReadAsStreamAsync())
        using (var progress = new ProgressBar())
        {
            var relativeProgress = new Progress<long>(bytes => progress.Report((double)bytes / update.Size));
            await download.CopyToAsync(file, 81920, relativeProgress);
        }

        await using var archive = File.OpenRead(filePath);
        if (archive.Length != update.Size ||
            !string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(archive)), update.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The downloaded archive does not match the GitHub release asset.");
    }

    private static bool IsHex(string? value, int length) => value?.Length == length && value.All(Uri.IsHexDigit);

    internal sealed record WindowsUpdate(string Tag, string Commit, string DownloadUrl, long Size, string Sha256);

    private sealed record GitHubRelease(
        [property: JsonPropertyName("tag_name")] string? Tag,
        [property: JsonPropertyName("target_commitish")] string? Commit,
        [property: JsonPropertyName("assets")] GitHubReleaseAsset[]? Assets);

    private sealed record GitHubReleaseAsset(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("browser_download_url")] string? DownloadUrl,
        [property: JsonPropertyName("size")] long Size,
        [property: JsonPropertyName("digest")] string? Digest);

    private sealed record GitHubComparison([property: JsonPropertyName("status")] string? Status);
}

/// <summary>
/// Copied from https://stackoverflow.com/a/46497896
/// </summary>
public static class StreamExtensions
{
    public static async Task CopyToAsync(this Stream source, Stream destination, int bufferSize, IProgress<long>? progress = null, CancellationToken cancellationToken = default)
    {
        if (source == null)
            throw new ArgumentNullException(nameof(source));
        if (!source.CanRead)
            throw new ArgumentException("Has to be readable", nameof(source));
        if (destination == null)
            throw new ArgumentNullException(nameof(destination));
        if (!destination.CanWrite)
            throw new ArgumentException("Has to be writable", nameof(destination));
        if (bufferSize < 0)
            throw new ArgumentOutOfRangeException(nameof(bufferSize));

        var buffer = new byte[bufferSize];
        long totalBytesRead = 0;
        int bytesRead;
        while ((bytesRead = await source.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) != 0)
        {
            await destination.WriteAsync(buffer, 0, bytesRead, cancellationToken).ConfigureAwait(false);
            totalBytesRead += bytesRead;
            progress?.Report(totalBytesRead);
        }
    }
}
