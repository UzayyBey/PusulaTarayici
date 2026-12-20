using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;

namespace PusulaTarayici
{
    public static class UpdateService
    {
        private const string GitHubOwner = "UzayyBey";
        private const string GitHubRepo = "PusulaTarayici";
        private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };

        static UpdateService()
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("PusulaTarayici-Updater/1.0");
        }

        public static Version GetCurrentVersion()
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v != null ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(1, 0, 0);
        }

        public static async Task CheckForUpdatesAsync(bool manualCheck, Action<string>? showToast = null)
        {
            try
            {
                string apiUrl = $"https://api.github.com/repos/{GitHubOwner}/{GitHubRepo}/releases/latest";
                using var response = await _http.GetAsync(apiUrl);

                if (!response.IsSuccessStatusCode)
                {
                    if (manualCheck)
                        showToast?.Invoke("Güncelleme kontrol edilemedi (Depo gizli veya henüz Release yok).");
                    return;
                }

                string json = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                string tagName = root.GetProperty("tag_name").GetString() ?? "";
                string cleanTag = tagName.TrimStart('v', 'V');
                string htmlUrl = root.GetProperty("html_url").GetString() ?? "";

                if (!Version.TryParse(cleanTag, out Version? latestVersion))
                {
                    if (manualCheck) showToast?.Invoke("Sürüm bilgisi okunamadı.");
                    return;
                }

                Version currentVersion = GetCurrentVersion();
                if (latestVersion <= currentVersion)
                {
                    if (manualCheck)
                        showToast?.Invoke($"✓ Pusula güncel (v{currentVersion}).");
                    return;
                }

                string? exeDownloadUrl = null;
                string? exeFileName = null;

                if (root.TryGetProperty("assets", out var assets))
                {
                    foreach (var asset in assets.EnumerateArray())
                    {
                        string name = asset.GetProperty("name").GetString() ?? "";
                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            exeFileName = name;
                            exeDownloadUrl = asset.GetProperty("browser_download_url").GetString();
                            break;
                        }
                    }
                }

                var result = MessageBox.Show(
                    $"Pusula Tarayıcı için yeni bir sürüm mevcut!\n\nMevcut sürüm: v{currentVersion}\nYeni sürüm: v{latestVersion}\n\nŞimdi indirip güncellemek ister misiniz?",
                    "Pusula Güncellemesi",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);

                if (result != MessageBoxResult.Yes) return;

                if (!string.IsNullOrEmpty(exeDownloadUrl) && !string.IsNullOrEmpty(exeFileName))
                {
                    showToast?.Invoke("⬇ Yeni sürüm indiriliyor, lütfen bekleyin...");
                    string tempPath = Path.Combine(Path.GetTempPath(), exeFileName);

                    using (var dlStream = await _http.GetStreamAsync(exeDownloadUrl))
                    using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        await dlStream.CopyToAsync(fs);
                    }

                    Process.Start(new ProcessStartInfo(tempPath) { UseShellExecute = true });
                    Application.Current.Shutdown();
                }
                else if (!string.IsNullOrEmpty(htmlUrl))
                {
                    Process.Start(new ProcessStartInfo(htmlUrl) { UseShellExecute = true });
                }
            }
            catch
            {
                if (manualCheck)
                    showToast?.Invoke("Güncelleme sunucusuna ulaşılamadı.");
            }
        }
    }
}
