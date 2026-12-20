using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace PusulaTarayici
{
    public partial class MainWindow : Window
    {
        private const string HomeUrl = "pusula://baslangic";
        private const string CloudSyncApiUrl = "";

        private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };

        private readonly string _rootDataDir;
        private readonly string _accountsFile;
        private readonly string _activeUserFile;
        private readonly string _userDataDir;

        private UserAccount? _currentAccount;
        private string _selectedAvatarColor = "#38BDF8";
        private string _profileDir = "";
        private string _bookmarksFile = "";
        private string _historyFile = "";
        private string _sessionFile = "";
        private string _settingsFile = "";

        private CoreWebView2Environment? _webViewEnv;
        private WebView2? _splitWebView;
        private bool _isSplitViewOpen;
        private bool _isLoadingSettingsUi;

        private bool _adBlockEnabled = true;
        private int _totalBlockedCount = 0;

        private readonly DispatcherTimer _ramTimer;
        private readonly DispatcherTimer _toastTimer;
        private readonly Stack<string> _closedTabs = new();

        private static readonly string[] BlockedDomains =
        {
            "doubleclick.net", "googlesyndication.com", "googleadservices.com",
            "adservice.google.", "pagead2.googlesyndication.com", "tpc.googlesyndication.com",
            "taboola.com", "outbrain.com", "adnxs.com", "criteo.com", "criteo.net",
            "pubmatic.com", "rubiconproject.com", "openx.net", "casalemedia.com",
            "adsrvr.org", "moatads.com", "scorecardresearch.com", "quantserve.com",
            "amazon-adsystem.com", "adform.net", "mgid.com", "popads.net",
            "popcash.net", "propellerads.com", "zedo.com", "advertising.com",
            "adroll.com", "hotjar.com", "clarity.ms", "yandex.ru/metrika", "mc.yandex.ru"
        };

        private class BrowserTab
        {
            public required Border TabElement { get; init; }
            public required TextBlock TitleText { get; init; }
            public required WebView2 WebView { get; init; }
            public bool IsIncognito { get; init; }
            public bool IsLoading { get; set; }
            public bool IsStartPage { get; set; }
            public bool ForceDarkMode { get; set; }
            public bool IsSleeping { get; set; }
            public bool IsMuted { get; set; }
            public string RawTitle { get; set; } = "Pusula";
        }

        public class BrowserSettings
        {
            public string SearchEngine { get; set; } = "Google";
            public bool RestoreLastSession { get; set; } = true;
            public bool AdBlockEnabledByDefault { get; set; } = true;
        }

        public class UserAccount
        {
            public string Username { get; set; } = "";
            public string DisplayName { get; set; } = "";
            public string Email { get; set; } = "";
            public string AvatarColor { get; set; } = "#38BDF8";
            public string Salt { get; set; } = "";
            public string PasswordHash { get; set; } = "";
            public string RecoveryKey { get; set; } = "";
            public DateTime CreatedAt { get; set; }
        }

        public class ProfileBackupPayload
        {
            public string Username { get; set; } = "";
            public List<BookmarkItem> Bookmarks { get; set; } = new();
            public List<HistoryItem> History { get; set; } = new();
            public List<string> SessionUrls { get; set; } = new();
            public BrowserSettings? Settings { get; set; }
            public DateTime SyncedAt { get; set; }
        }

        public class BookmarkItem
        {
            public string Title { get; set; } = "";
            public string Url { get; set; } = "";
        }

        public class HistoryItem
        {
            public string Title { get; set; } = "";
            public string Url { get; set; } = "";
            public DateTime VisitedAt { get; set; }
        }

        public class DownloadItem : INotifyPropertyChanged
        {
            private double _progress;
            private bool _isIndeterminate = true;
            private string _statusText = "Başlatılıyor...";
            private bool _isInProgress = true;
            private bool _isCompleted;

            public string FileName { get; set; } = "";
            public string FilePath { get; set; } = "";
            public CoreWebView2DownloadOperation? Operation { get; set; }

            public double Progress
            {
                get => _progress;
                set { _progress = value; OnPropertyChanged(nameof(Progress)); }
            }

            public bool IsIndeterminate
            {
                get => _isIndeterminate;
                set { _isIndeterminate = value; OnPropertyChanged(nameof(IsIndeterminate)); }
            }

            public string StatusText
            {
                get => _statusText;
                set { _statusText = value; OnPropertyChanged(nameof(StatusText)); }
            }

            public bool IsInProgress
            {
                get => _isInProgress;
                set
                {
                    _isInProgress = value;
                    OnPropertyChanged(nameof(IsInProgress));
                    OnPropertyChanged(nameof(ProgressVisibility));
                    OnPropertyChanged(nameof(CancelVisibility));
                }
            }

            public bool IsCompleted
            {
                get => _isCompleted;
                set
                {
                    _isCompleted = value;
                    OnPropertyChanged(nameof(IsCompleted));
                    OnPropertyChanged(nameof(CompletedVisibility));
                }
            }

            public Visibility ProgressVisibility => IsInProgress ? Visibility.Visible : Visibility.Collapsed;
            public Visibility CancelVisibility => IsInProgress ? Visibility.Visible : Visibility.Collapsed;
            public Visibility CompletedVisibility => IsCompleted ? Visibility.Visible : Visibility.Collapsed;

            public event PropertyChangedEventHandler? PropertyChanged;
            private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        private readonly List<BrowserTab> _tabs = new();
        private BrowserTab? _activeTab;
        private List<BookmarkItem> _bookmarks = new();
        private List<HistoryItem> _history = new();
        private List<UserAccount> _accounts = new();
        private BrowserSettings _settings = new();
        private readonly ObservableCollection<DownloadItem> _downloads = new();

        public MainWindow()
        {
            InitializeComponent();

            _rootDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "PusulaTarayici");
            _userDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PusulaTarayici", "WebView2Data");

            Directory.CreateDirectory(_rootDataDir);
            Directory.CreateDirectory(_userDataDir);

            _accountsFile = Path.Combine(_rootDataDir, "accounts.json");
            _activeUserFile = Path.Combine(_rootDataDir, "active_user.txt");

            DownloadsList.ItemsSource = _downloads;
            LoadAccounts();

            string? savedUser = File.Exists(_activeUserFile) ? File.ReadAllText(_activeUserFile).Trim() : null;
            var acc = string.IsNullOrEmpty(savedUser)
                ? null
                : _accounts.FirstOrDefault(a => a.Username.Equals(savedUser, StringComparison.OrdinalIgnoreCase));
            SetActiveProfile(acc);

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            _toastTimer.Tick += (s, e) => { ToastBorder.Visibility = Visibility.Collapsed; _toastTimer.Stop(); };

            _ramTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _ramTimer.Tick += (s, e) => UpdateRamDisplay();
            _ramTimer.Start();
            UpdateRamDisplay();

            RestoreSessionOrStart();
            _ = UpdateService.CheckForUpdatesAsync(false, ShowToast);
        }

        private (string ActionUrl, string ParamName, string SearchTemplate) GetSearchEngineConfig()
        {
            return _settings.SearchEngine switch
            {
                "DuckDuckGo" => ("https://duckduckgo.com/", "q", "https://duckduckgo.com/?q={0}"),
                "Yandex" => ("https://yandex.com.tr/search/", "text", "https://yandex.com.tr/search/?text={0}"),
                "Bing" => ("https://www.bing.com/search", "q", "https://www.bing.com/search?q={0}"),
                _ => ("https://www.google.com/search", "q", "https://www.google.com/search?q={0}")
            };
        }

        private void ApplySettingsToUi()
        {
            _isLoadingSettingsUi = true;
            EngineGoogle.IsChecked = _settings.SearchEngine == "Google";
            EngineDuckDuckGo.IsChecked = _settings.SearchEngine == "DuckDuckGo";
            EngineYandex.IsChecked = _settings.SearchEngine == "Yandex";
            EngineBing.IsChecked = _settings.SearchEngine == "Bing";

            RestoreSessionCheck.IsChecked = _settings.RestoreLastSession;
            DefaultAdBlockCheck.IsChecked = _settings.AdBlockEnabledByDefault;

            _adBlockEnabled = _settings.AdBlockEnabledByDefault;
            UpdateShieldVisual();
            _isLoadingSettingsUi = false;
        }

        private void SaveSettings()
        {
            try { File.WriteAllText(_settingsFile, JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true })); }
            catch { }
        }

        private void SearchEngine_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingSettingsUi) return;

            if (EngineDuckDuckGo.IsChecked == true) _settings.SearchEngine = "DuckDuckGo";
            else if (EngineYandex.IsChecked == true) _settings.SearchEngine = "Yandex";
            else if (EngineBing.IsChecked == true) _settings.SearchEngine = "Bing";
            else _settings.SearchEngine = "Google";

            SaveSettings();
            ShowToast($"Arama motoru: {_settings.SearchEngine}");
        }

        private void SettingsOption_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingSettingsUi) return;
            _settings.RestoreLastSession = RestoreSessionCheck.IsChecked == true;
            _settings.AdBlockEnabledByDefault = DefaultAdBlockCheck.IsChecked == true;
            SaveSettings();
        }

                private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            ShowToast("🔄 Güncellemeler denetleniyor...");
            await UpdateService.CheckForUpdatesAsync(true, ShowToast);
        }

        private async void ClearBrowsingData_Click(object sender, RoutedEventArgs e)
        {
            var webView = _activeTab?.WebView;
            if (webView?.CoreWebView2 == null) return;

            try
            {
                await webView.CoreWebView2.Profile.ClearBrowsingDataAsync();
                ShowToast("🧹 Çerezler ve önbellek temizlendi.");
            }
            catch (Exception ex)
            {
                ShowToast($"Temizlenemedi: {ex.Message}");
            }
        }

        private void AdjustZoom(double delta)
        {
            if (_activeTab?.WebView == null) return;
            double next = Math.Clamp(Math.Round(_activeTab.WebView.ZoomFactor + delta, 2), 0.5, 2.5);
            _activeTab.WebView.ZoomFactor = next;
            UpdateZoomText();
            ShowToast($"🔍 Yakınlaştırma: %{Math.Round(next * 100)}");
        }

        private void ResetZoom()
        {
            if (_activeTab?.WebView == null) return;
            _activeTab.WebView.ZoomFactor = 1.0;
            UpdateZoomText();
            ShowToast("🔍 Yakınlaştırma: %100");
        }

        private void UpdateZoomText()
        {
            double z = _activeTab?.WebView.ZoomFactor ?? 1.0;
            ZoomLevelText.Text = $"%{Math.Round(z * 100)}";
        }

        private void ZoomIn_Click(object sender, RoutedEventArgs e) => AdjustZoom(0.1);
        private void ZoomOut_Click(object sender, RoutedEventArgs e) => AdjustZoom(-0.1);
        private void ZoomReset_Click(object sender, RoutedEventArgs e) => ResetZoom();

        private void ToggleMuteTab_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab?.WebView.CoreWebView2 == null) return;
            _activeTab.IsMuted = !_activeTab.IsMuted;
            _activeTab.WebView.CoreWebView2.IsMuted = _activeTab.IsMuted;
            UpdateTabTitleText(_activeTab);
            UpdateMuteButton();
            ShowToast(_activeTab.IsMuted ? "🔇 Sekme sesi kapatıldı." : "🔊 Sekme sesi açıldı.");
        }

        private void UpdateMuteButton()
        {
            bool muted = _activeTab?.IsMuted == true;
            MuteButton.Content = muted ? "🔇" : "🔊";
            MuteButton.Foreground = muted
                ? new SolidColorBrush(Color.FromRgb(248, 113, 113))
                : new SolidColorBrush(Color.FromRgb(212, 212, 216));
        }

        private static void UpdateTabTitleText(BrowserTab tab)
        {
            string prefix = "";
            if (tab.IsIncognito) prefix += "🕵 ";
            if (tab.IsMuted) prefix += "🔇 ";
            tab.TitleText.Text = prefix + tab.RawTitle;
        }

        private static string GenerateSalt() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));

        private static string HashPasswordPbkdf2(string password, string saltBase64)
        {
            byte[] salt = Convert.FromBase64String(saltBase64);
            byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(password),
                salt,
                100_000,
                HashAlgorithmName.SHA256,
                32);
            return Convert.ToHexString(hash);
        }

        private static string GenerateRecoveryKey()
        {
            const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            string Part() => new string(Enumerable.Range(0, 4).Select(_ => chars[RandomNumberGenerator.GetInt32(chars.Length)]).ToArray());
            return $"PSL-{Part()}-{Part()}";
        }

        private void LoadAccounts()
        {
            try
            {
                if (File.Exists(_accountsFile))
                    _accounts = JsonSerializer.Deserialize<List<UserAccount>>(File.ReadAllText(_accountsFile)) ?? new();
            }
            catch { _accounts = new(); }
        }

        private void SaveAccounts()
        {
            try { File.WriteAllText(_accountsFile, JsonSerializer.Serialize(_accounts, new JsonSerializerOptions { WriteIndented = true })); }
            catch { }
        }

        private void SetActiveProfile(UserAccount? account)
        {
            _currentAccount = account;
            string folderName = account == null ? "Misafir" : SanitizeFolderName(account.Username);
            _profileDir = Path.Combine(_rootDataDir, "Profiles", folderName);
            Directory.CreateDirectory(_profileDir);

            _bookmarksFile = Path.Combine(_profileDir, "bookmarks.json");
            _historyFile = Path.Combine(_profileDir, "history.json");
            _sessionFile = Path.Combine(_profileDir, "session.json");
            _settingsFile = Path.Combine(_profileDir, "settings.json");

            try
            {
                if (account == null) File.Delete(_activeUserFile);
                else File.WriteAllText(_activeUserFile, account.Username);
            }
            catch { }

            LoadProfileData();
            ApplySettingsToUi();
            RenderBookmarksBar();
            UpdateAccountUi();
        }

        private static string SanitizeFolderName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name.ToLowerInvariant();
        }

        private void UpdateAccountUi()
        {
            bool loggedIn = _currentAccount != null;
            string display = string.IsNullOrWhiteSpace(_currentAccount?.DisplayName)
                ? (_currentAccount?.Username ?? "Giriş")
                : _currentAccount!.DisplayName;

            AccountButton.Content = loggedIn ? $"👤 {display}" : "👤 Giriş";
            AccountButton.Foreground = loggedIn
                ? (Brush)(new BrushConverter().ConvertFromString(_currentAccount!.AvatarColor) ?? Brushes.DeepSkyBlue)
                : new SolidColorBrush(Color.FromRgb(244, 244, 245));

            AuthFormPanel.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
            ProfileInfoPanel.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;

            if (loggedIn && _currentAccount != null)
            {
                ProfileDisplayNameText.Text = display;
                ProfileHandleText.Text = $"@{_currentAccount.Username}" + (string.IsNullOrEmpty(_currentAccount.Email) ? "" : $" • {_currentAccount.Email}");
                ProfileInitialText.Text = display[..1].ToUpperInvariant();
                ProfileAvatarCircle.Background = (Brush)(new BrushConverter().ConvertFromString(_currentAccount.AvatarColor) ?? Brushes.DeepSkyBlue);
                ProfileRecoveryKeyText.Text = string.IsNullOrEmpty(_currentAccount.RecoveryKey) ? "Yok" : _currentAccount.RecoveryKey;
                ProfileStatsText.Text = $"{_bookmarks.Count} Yer İmi • {_history.Count} Geçmiş Kaydı";
                SyncStatusText.Text = string.IsNullOrEmpty(CloudSyncApiUrl)
                    ? "● Yerel Profil Aktif"
                    : "● Bulut Senkronizasyon Aktif";
            }
        }

        private void SwitchToLoginTab_Click(object sender, RoutedEventArgs e)
        {
            LoginFormSection.Visibility = Visibility.Visible;
            RegisterFormSection.Visibility = Visibility.Collapsed;
            ResetFormSection.Visibility = Visibility.Collapsed;
            AuthErrorText.Visibility = Visibility.Collapsed;

            TabLoginBtn.Background = new SolidColorBrush(Color.FromRgb(39, 39, 42));
            TabLoginBtn.Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248));
            TabRegisterBtn.Background = Brushes.Transparent;
            TabRegisterBtn.Foreground = new SolidColorBrush(Color.FromRgb(161, 161, 170));
        }

        private void SwitchToRegisterTab_Click(object sender, RoutedEventArgs e)
        {
            LoginFormSection.Visibility = Visibility.Collapsed;
            RegisterFormSection.Visibility = Visibility.Visible;
            ResetFormSection.Visibility = Visibility.Collapsed;
            AuthErrorText.Visibility = Visibility.Collapsed;

            TabRegisterBtn.Background = new SolidColorBrush(Color.FromRgb(39, 39, 42));
            TabRegisterBtn.Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248));
            TabLoginBtn.Background = Brushes.Transparent;
            TabLoginBtn.Foreground = new SolidColorBrush(Color.FromRgb(161, 161, 170));
        }

        private void SwitchToResetTab_Click(object sender, RoutedEventArgs e)
        {
            LoginFormSection.Visibility = Visibility.Collapsed;
            RegisterFormSection.Visibility = Visibility.Collapsed;
            ResetFormSection.Visibility = Visibility.Visible;
            AuthErrorText.Visibility = Visibility.Collapsed;
        }

        private void PickAvatarColor_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button clicked || clicked.Tag is not string hex) return;
            _selectedAvatarColor = hex;
            foreach (Button b in AvatarColorPicker.Children.OfType<Button>())
                b.BorderBrush = b == clicked ? Brushes.White : Brushes.Transparent;
        }

        private void RegPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
        {
            string p = RegPasswordBox.Password;
            int score = 0;
            if (p.Length >= 6) score++;
            if (p.Length >= 10) score++;
            if (Regex.IsMatch(p, "[A-Z]") && Regex.IsMatch(p, "[a-z]")) score++;
            if (Regex.IsMatch(p, "[0-9]")) score++;
            if (Regex.IsMatch(p, "[^a-zA-Z0-9]")) score++;

            if (p.Length == 0) { PasswordStrengthText.Text = "Şifre gücü: -"; PasswordStrengthText.Foreground = new SolidColorBrush(Color.FromRgb(113, 113, 122)); }
            else if (score <= 2) { PasswordStrengthText.Text = "Şifre gücü: Zayıf"; PasswordStrengthText.Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113)); }
            else if (score == 3) { PasswordStrengthText.Text = "Şifre gücü: Orta"; PasswordStrengthText.Foreground = new SolidColorBrush(Color.FromRgb(250, 204, 21)); }
            else { PasswordStrengthText.Text = "Şifre gücü: Güçlü"; PasswordStrengthText.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128)); }
        }

        private async void Register_Click(object sender, RoutedEventArgs e)
        {
            string displayName = RegDisplayNameBox.Text.Trim();
            string user = RegUsernameBox.Text.Trim();
            string email = RegEmailBox.Text.Trim();
            string pass = RegPasswordBox.Password;
            string confirm = RegConfirmPasswordBox.Password;

            if (displayName.Length < 2) { ShowAuthError("Görünen ad en az 2 karakter olmalıdır."); return; }
            if (!Regex.IsMatch(user, "^[a-zA-Z0-9_.-]{3,24}$")) { ShowAuthError("Kullanıcı adı 3-24 karakter olmalı ve sadece harf, rakam veya _ . - içermelidir."); return; }
            if (!Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$")) { ShowAuthError("Geçerli bir e-posta adresi girin."); return; }
            if (pass.Length < 6) { ShowAuthError("Şifre en az 6 karakter olmalıdır."); return; }
            if (pass != confirm) { ShowAuthError("Şifreler birbiriyle eşleşmiyor."); return; }
            if (_accounts.Any(a => a.Username.Equals(user, StringComparison.OrdinalIgnoreCase) || a.Email.Equals(email, StringComparison.OrdinalIgnoreCase)))
            {
                ShowAuthError("Bu kullanıcı adı veya e-posta zaten kayıtlı.");
                return;
            }

            string salt = GenerateSalt();
            var newAcc = new UserAccount
            {
                Username = user,
                DisplayName = displayName,
                Email = email,
                AvatarColor = _selectedAvatarColor,
                Salt = salt,
                PasswordHash = HashPasswordPbkdf2(pass, salt),
                RecoveryKey = GenerateRecoveryKey(),
                CreatedAt = DateTime.Now
            };

            _accounts.Add(newAcc);
            SaveAccounts();

            RegDisplayNameBox.Clear();
            RegUsernameBox.Clear();
            RegEmailBox.Clear();
            RegPasswordBox.Clear();
            RegConfirmPasswordBox.Clear();
            AuthErrorText.Visibility = Visibility.Collapsed;

            SaveCurrentSession();
            SetActiveProfile(newAcc);
            await SyncToCloudIfConfiguredAsync();
            ShowToast($"Hoş geldin {newAcc.DisplayName}! Kurtarma kodunu saklamayı unutma.");
        }

        private async void Login_Click(object sender, RoutedEventArgs e)
        {
            string id = LoginIdentifierBox.Text.Trim();
            string pass = LoginPasswordBox.Password;

            var acc = _accounts.FirstOrDefault(a =>
                a.Username.Equals(id, StringComparison.OrdinalIgnoreCase) ||
                a.Email.Equals(id, StringComparison.OrdinalIgnoreCase));

            if (acc == null || string.IsNullOrEmpty(acc.Salt) || acc.PasswordHash != HashPasswordPbkdf2(pass, acc.Salt))
            {
                ShowAuthError("Kullanıcı adı/e-posta veya şifre hatalı.");
                return;
            }

            LoginPasswordBox.Clear();
            AuthErrorText.Visibility = Visibility.Collapsed;

            SaveCurrentSession();
            SetActiveProfile(acc);
            await PullFromCloudIfConfiguredAsync();
            ReloadProfileTabs();
            ShowToast($"Tekrar hoş geldin, {acc.DisplayName}!");
        }

        private void ResetPassword_Click(object sender, RoutedEventArgs e)
        {
            string user = ResetUsernameBox.Text.Trim();
            string key = ResetKeyBox.Text.Trim().ToUpperInvariant();
            string newPass = ResetNewPasswordBox.Password;

            if (newPass.Length < 6) { ShowAuthError("Yeni şifre en az 6 karakter olmalıdır."); return; }

            var acc = _accounts.FirstOrDefault(a => a.Username.Equals(user, StringComparison.OrdinalIgnoreCase));
            if (acc == null || !acc.RecoveryKey.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                ShowAuthError("Kullanıcı adı veya kurtarma kodu hatalı.");
                return;
            }

            acc.Salt = GenerateSalt();
            acc.PasswordHash = HashPasswordPbkdf2(newPass, acc.Salt);
            SaveAccounts();

            ResetUsernameBox.Clear();
            ResetKeyBox.Clear();
            ResetNewPasswordBox.Clear();
            SwitchToLoginTab_Click(sender, e);
            ShowToast("Şifreniz güncellendi. Şimdi giriş yapabilirsiniz.");
        }

        private void CopyRecoveryKey_Click(object sender, RoutedEventArgs e)
        {
            if (_currentAccount != null && !string.IsNullOrEmpty(_currentAccount.RecoveryKey))
            {
                Clipboard.SetText(_currentAccount.RecoveryKey);
                ShowToast("Kurtarma kodu panoya kopyalandı.");
            }
        }

        private void Logout_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentSession();
            SetActiveProfile(null);
            ReloadProfileTabs();
            ShowToast("Hesaptan çıkış yapıldı (Misafir modu).");
        }

        private async void SyncNow_Click(object sender, RoutedEventArgs e)
        {
            SaveBookmarks();
            SaveHistory();
            SaveSettings();
            SaveCurrentSession();
            await SyncToCloudIfConfiguredAsync();
            UpdateAccountUi();
            ShowToast("☁ Profil verileri kaydedildi.");
        }

        private void ExportBackup_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog
            {
                Title = "Pusula Hesap Yedeğini Kaydet",
                Filter = "Pusula Yedek Dosyası (*.pusula)|*.pusula",
                FileName = $"Pusula_{_currentAccount?.Username ?? "Misafir"}_{DateTime.Now:yyyyMMdd}.pusula"
            };

            if (dlg.ShowDialog() == true)
            {
                try
                {
                    File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(BuildBackupPayload(), new JsonSerializerOptions { WriteIndented = true }));
                    ShowToast("📦 Hesap yedeği dışa aktarıldı.");
                }
                catch (Exception ex) { ShowToast($"Yedeklenemedi: {ex.Message}"); }
            }
        }

        private void ImportBackup_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Pusula Hesap Yedeğini Seç",
                Filter = "Pusula Yedek Dosyası (*.pusula)|*.pusula"
            };

            if (dlg.ShowDialog() == true)
            {
                try
                {
                    var payload = JsonSerializer.Deserialize<ProfileBackupPayload>(File.ReadAllText(dlg.FileName));
                    if (payload == null) return;

                    _bookmarks = payload.Bookmarks ?? new();
                    _history = payload.History ?? new();
                    if (payload.Settings != null) _settings = payload.Settings;

                    SaveBookmarks();
                    SaveHistory();
                    SaveSettings();
                    ApplySettingsToUi();

                    if (payload.SessionUrls != null && payload.SessionUrls.Count > 0)
                        File.WriteAllText(_sessionFile, JsonSerializer.Serialize(payload.SessionUrls));

                    RenderBookmarksBar();
                    UpdateAccountUi();
                    ReloadProfileTabs();
                    ShowToast("📥 Yedek başarıyla geri yüklendi.");
                }
                catch (Exception ex) { ShowToast($"Geri yüklenemedi: {ex.Message}"); }
            }
        }

        private ProfileBackupPayload BuildBackupPayload() => new()
        {
            Username = _currentAccount?.Username ?? "Misafir",
            Bookmarks = _bookmarks,
            History = _history.Take(500).ToList(),
            SessionUrls = _tabs
                .Where(t => !t.IsIncognito)
                .Select(t => t.IsStartPage ? HomeUrl : (t.WebView.Source?.ToString() ?? HomeUrl))
                .ToList(),
            Settings = _settings,
            SyncedAt = DateTime.UtcNow
        };

        private async Task SyncToCloudIfConfiguredAsync()
        {
            if (string.IsNullOrWhiteSpace(CloudSyncApiUrl) || _currentAccount == null) return;
            try
            {
                string json = JsonSerializer.Serialize(BuildBackupPayload());
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                await _http.PostAsync($"{CloudSyncApiUrl.TrimEnd('/')}/sync/{Uri.EscapeDataString(_currentAccount.Username)}", content);
            }
            catch { }
        }

        private async Task PullFromCloudIfConfiguredAsync()
        {
            if (string.IsNullOrWhiteSpace(CloudSyncApiUrl) || _currentAccount == null) return;
            try
            {
                string json = await _http.GetStringAsync($"{CloudSyncApiUrl.TrimEnd('/')}/sync/{Uri.EscapeDataString(_currentAccount.Username)}");
                var payload = JsonSerializer.Deserialize<ProfileBackupPayload>(json);
                if (payload != null)
                {
                    _bookmarks = payload.Bookmarks ?? _bookmarks;
                    _history = payload.History ?? _history;
                    if (payload.Settings != null) _settings = payload.Settings;
                    SaveBookmarks();
                    SaveHistory();
                    SaveSettings();
                    ApplySettingsToUi();
                    if (payload.SessionUrls != null && payload.SessionUrls.Count > 0)
                        File.WriteAllText(_sessionFile, JsonSerializer.Serialize(payload.SessionUrls));
                    RenderBookmarksBar();
                    UpdateAccountUi();
                }
            }
            catch { }
        }

        private void ShowAuthError(string msg)
        {
            AuthErrorText.Text = msg;
            AuthErrorText.Visibility = Visibility.Visible;
        }

        private void ReloadProfileTabs()
        {
            foreach (var t in _tabs.ToList())
            {
                TabStripPanel.Children.Remove(t.TabElement);
                WebViewHost.Children.Remove(t.WebView);
                t.WebView.Dispose();
            }
            _tabs.Clear();
            _activeTab = null;
            RestoreSessionOrStart();
            _ = UpdateService.CheckForUpdatesAsync(false, ShowToast);
        }

        private void ShowToast(string message)
        {
            ToastText.Text = message;
            ToastBorder.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void UpdateRamDisplay()
        {
            try
            {
                long mb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
                RamButton.Content = $"⚡ {mb} MB";
            }
            catch { }
        }

        private async Task<CoreWebView2Environment> GetEnvironmentAsync()
        {
            if (_webViewEnv == null)
                _webViewEnv = await CoreWebView2Environment.CreateAsync(null, _userDataDir);
            return _webViewEnv;
        }

        private void LoadProfileData()
        {
            try
            {
                _bookmarks = File.Exists(_bookmarksFile)
                    ? JsonSerializer.Deserialize<List<BookmarkItem>>(File.ReadAllText(_bookmarksFile)) ?? new()
                    : new();
                _history = File.Exists(_historyFile)
                    ? JsonSerializer.Deserialize<List<HistoryItem>>(File.ReadAllText(_historyFile)) ?? new()
                    : new();
                _settings = File.Exists(_settingsFile)
                    ? JsonSerializer.Deserialize<BrowserSettings>(File.ReadAllText(_settingsFile)) ?? new()
                    : new();
            }
            catch
            {
                _bookmarks = new();
                _history = new();
                _settings = new();
            }
        }

        private void RestoreSessionOrStart()
        {
            if (_settings.RestoreLastSession)
            {
                try
                {
                    if (File.Exists(_sessionFile))
                    {
                        var urls = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_sessionFile));
                        if (urls != null && urls.Count > 0)
                        {
                            foreach (var u in urls) AddNewTab(u, false);
                            return;
                        }
                    }
                }
                catch { }
            }

            AddNewTab(HomeUrl, false);
        }

        private void SaveCurrentSession()
        {
            try
            {
                var sessionUrls = _tabs
                    .Where(t => !t.IsIncognito)
                    .Select(t => t.IsStartPage ? HomeUrl : (t.WebView.Source?.ToString() ?? HomeUrl))
                    .Where(u => !string.IsNullOrWhiteSpace(u))
                    .ToList();

                File.WriteAllText(_sessionFile, JsonSerializer.Serialize(sessionUrls));
            }
            catch { }
        }

        private void Window_Closing(object? sender, CancelEventArgs e) => SaveCurrentSession();

        private void SaveBookmarks()
        {
            try { File.WriteAllText(_bookmarksFile, JsonSerializer.Serialize(_bookmarks, new JsonSerializerOptions { WriteIndented = true })); }
            catch { }
        }

        private void SaveHistory()
        {
            try { File.WriteAllText(_historyFile, JsonSerializer.Serialize(_history.Take(500).ToList(), new JsonSerializerOptions { WriteIndented = true })); }
            catch { }
        }

        private string GetStartPageHtml(bool isIncognito)
        {
            var engine = GetSearchEngineConfig();
            string greeting = !isIncognito && _currentAccount != null
                ? $"Hoş geldin, {_currentAccount.DisplayName}"
                : (isIncognito ? "PUSULA GİZLİ" : "PUSULA");
            string badge = isIncognito
                ? "🕵 Gizli Mod Aktif &nbsp;•&nbsp; Geçmiş ve Çerezler Kaydedilmez"
                : $"🛡 Pusula Kalkanı Aktif &nbsp;•&nbsp; Arama: <b>{_settings.SearchEngine}</b> &nbsp;•&nbsp; Engellenen: <b>{_totalBlockedCount}</b>";
            string accent = isIncognito ? "#c084fc" : (_currentAccount?.AvatarColor ?? "#38bdf8");
            string bgGrad = isIncognito
                ? "radial-gradient(circle at 50% 0%, #2e1065 0%, #141417 55%)"
                : "radial-gradient(circle at 50% 0%, #1e293b 0%, #141417 55%)";

            return $@"<!DOCTYPE html>
<html lang=""tr"">
<head>
<meta charset=""utf-8"">
<title>{(isIncognito ? "Gizli Sekme" : "Pusula Başlangıç")}</title>
<style>
  * {{ box-sizing: border-box; margin: 0; padding: 0; font-family: 'Segoe UI', system-ui, sans-serif; }}
  body {{
    background: {bgGrad};
    color: #f4f4f5;
    min-height: 100vh;
    display: flex; flex-direction: column; align-items: center; justify-content: center;
    padding: 32px;
  }}
  .clock {{ font-size: 64px; font-weight: 300; letter-spacing: 2px; color: #f8fafc; }}
  .date {{ font-size: 14px; color: #94a3b8; margin-bottom: 28px; }}
  .brand {{ margin-bottom: 22px; font-size: 20px; font-weight: 600; letter-spacing: 2px; color: {accent}; }}
  .search-box {{
    width: 100%; max-width: 580px; background: #1c1c21; border: 1px solid #2e2e36;
    border-radius: 28px; padding: 6px 18px; display: flex; align-items: center;
    box-shadow: 0 10px 30px rgba(0,0,0,0.35); margin-bottom: 36px;
  }}
  .search-box:focus-within {{ border-color: {accent}; }}
  .search-box input {{ flex: 1; background: transparent; border: none; outline: none; color: #fff; font-size: 15px; padding: 10px 6px; }}
  .search-box button {{ background: {accent}; color: #0f172a; border: none; border-radius: 20px; padding: 8px 18px; font-weight: 600; cursor: pointer; font-size: 13px; }}
  .grid {{ display: grid; grid-template-columns: repeat(4, 120px); gap: 14px; margin-bottom: 34px; }}
  .card {{
    background: #1c1c21; border: 1px solid #27272a; border-radius: 14px; padding: 18px 10px;
    text-align: center; text-decoration: none; color: #e4e4e7; transition: transform .15s, border-color .15s;
  }}
  .card:hover {{ transform: translateY(-3px); border-color: {accent}; background: #23232a; }}
  .card .icon {{ font-size: 24px; margin-bottom: 8px; display: block; }}
  .card .label {{ font-size: 12px; color: #cbd5e1; }}
  .stats {{ font-size: 12px; color: #cbd5e1; background: rgba(255,255,255,0.05); border: 1px solid rgba(255,255,255,0.12); padding: 8px 16px; border-radius: 20px; }}
  .stats b {{ color: {accent}; }}
</style>
</head>
<body>
  <div class=""clock"" id=""clk"">--:--</div>
  <div class=""date"" id=""dt""></div>
  <div class=""brand"">{greeting}</div>
  <form class=""search-box"" action=""{engine.ActionUrl}"" method=""get"">
    <input type=""text"" name=""{engine.ParamName}"" placeholder=""{_settings.SearchEngine} ile ara veya üstten adres gir..."" autofocus autocomplete=""off"">
    <button type=""submit"">Ara</button>
  </form>
  <div class=""grid"">
    <a class=""card"" href=""https://www.youtube.com""><span class=""icon"">▶</span><span class=""label"">YouTube</span></a>
    <a class=""card"" href=""https://github.com""><span class=""icon"">⌘</span><span class=""label"">GitHub</span></a>
    <a class=""card"" href=""https://gemini.google.com""><span class=""icon"">✦</span><span class=""label"">Gemini</span></a>
    <a class=""card"" href=""https://x.com""><span class=""icon"">𝕏</span><span class=""label"">X</span></a>
  </div>
  <div class=""stats"">{badge}</div>
  <script>
    function tick() {{
      const n = new Date();
      document.getElementById('clk').textContent = n.toLocaleTimeString('tr-TR', {{ hour: '2-digit', minute: '2-digit' }});
      document.getElementById('dt').textContent = n.toLocaleDateString('tr-TR', {{ weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' }});
    }}
    tick(); setInterval(tick, 1000);
  </script>
</body>
</html>";
        }

        private async void AddNewTab(string url, bool isIncognito = false)
        {
            var webView = new WebView2
            {
                DefaultBackgroundColor = System.Drawing.Color.FromArgb(20, 20, 23),
                Visibility = Visibility.Collapsed
            };

            var titleText = new TextBlock
            {
                Text = isIncognito ? "🕵 Gizli" : "Pusula",
                Foreground = new SolidColorBrush(Color.FromRgb(228, 228, 231)),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
                MaxWidth = 150,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            var closeBtn = new Button
            {
                Content = "×",
                Background = Brushes.Transparent,
                Foreground = new SolidColorBrush(Color.FromRgb(161, 161, 170)),
                BorderThickness = new Thickness(0),
                FontSize = 14,
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(4, 0, 4, 0),
                Cursor = Cursors.Hand
            };

            var innerPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            innerPanel.Children.Add(titleText);
            innerPanel.Children.Add(closeBtn);

            var tabBorder = new Border
            {
                Child = innerPanel,
                CornerRadius = new CornerRadius(8, 8, 0, 0),
                Padding = new Thickness(12, 0, 8, 0),
                Height = 34,
                Margin = new Thickness(0, 0, 2, 0),
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent
            };

            var browserTab = new BrowserTab
            {
                TabElement = tabBorder,
                TitleText = titleText,
                WebView = webView,
                IsIncognito = isIncognito,
                RawTitle = isIncognito ? "Gizli" : "Pusula"
            };

            tabBorder.MouseLeftButtonDown += (s, e) => ActivateTab(browserTab);
            closeBtn.Click += (s, e) => { e.Handled = true; CloseTab(browserTab); };

            _tabs.Add(browserTab);
            TabStripPanel.Children.Add(tabBorder);
            WebViewHost.Children.Add(webView);

            ActivateTab(browserTab);

            try
            {
                var env = await GetEnvironmentAsync();
                var options = env.CreateCoreWebView2ControllerOptions();
                options.IsInPrivateModeEnabled = isIncognito;
                await webView.EnsureCoreWebView2Async(env, options);

                AttachAdBlock(webView);

                webView.CoreWebView2.NavigationStarting += (s, e) =>
                {
                    browserTab.IsLoading = true;
                    if (e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        browserTab.IsStartPage = false;
                    if (_activeTab == browserTab) UpdateLoadingUi(true);
                };

                webView.CoreWebView2.NavigationCompleted += async (s, e) =>
                {
                    browserTab.IsLoading = false;
                    if (_activeTab == browserTab)
                    {
                        UpdateLoadingUi(false);
                        UpdateBookmarkIcon();
                        UpdateDarkModeButton();
                        UpdateZoomText();
                    }

                    if (browserTab.ForceDarkMode && !browserTab.IsStartPage)
                        await ApplyForceDarkCssAsync(webView, true);

                    string currentUrl = webView.Source?.ToString() ?? "";
                    string currentTitle = string.IsNullOrWhiteSpace(webView.CoreWebView2.DocumentTitle)
                        ? currentUrl
                        : webView.CoreWebView2.DocumentTitle;

                    if (!browserTab.IsIncognito && e.IsSuccess && !browserTab.IsStartPage && currentUrl.StartsWith("http"))
                        AddHistoryEntry(currentTitle, currentUrl);
                };

                webView.CoreWebView2.DocumentTitleChanged += (s, e) =>
                {
                    browserTab.RawTitle = string.IsNullOrWhiteSpace(webView.CoreWebView2.DocumentTitle)
                        ? "Pusula"
                        : webView.CoreWebView2.DocumentTitle;
                    UpdateTabTitleText(browserTab);
                };

                webView.CoreWebView2.SourceChanged += (s, e) =>
                {
                    if (_activeTab == browserTab)
                    {
                        AddressBar.Text = browserTab.IsStartPage ? "" : (webView.Source?.ToString() ?? string.Empty);
                        UpdateBookmarkIcon();
                    }
                };

                webView.CoreWebView2.NewWindowRequested += (s, e) =>
                {
                    e.Handled = true;
                    Dispatcher.Invoke(() => AddNewTab(e.Uri, browserTab.IsIncognito));
                };

                webView.CoreWebView2.DownloadStarting += (s, e) => HandleDownloadStarting(e);

                NavigateTab(browserTab, url);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Sekme başlatılamadı: {ex.Message}", "Pusula", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void AttachAdBlock(WebView2 webView)
        {
            webView.CoreWebView2.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            webView.CoreWebView2.WebResourceRequested += (s, e) =>
            {
                if (!_adBlockEnabled) return;
                string reqUri = e.Request.Uri.ToLowerInvariant();
                foreach (string domain in BlockedDomains)
                {
                    if (reqUri.Contains(domain))
                    {
                        e.Response = webView.CoreWebView2.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
                        _totalBlockedCount++;
                        Dispatcher.Invoke(() => ShieldButton.Content = $"🛡 {_totalBlockedCount}");
                        return;
                    }
                }
            };
        }

        private void NavigateTab(BrowserTab tab, string input)
        {
            if (tab.WebView.CoreWebView2 == null) return;
            string trimmed = input.Trim();

            if (string.IsNullOrEmpty(trimmed) || trimmed.Equals(HomeUrl, StringComparison.OrdinalIgnoreCase))
            {
                tab.IsStartPage = true;
                tab.WebView.CoreWebView2.NavigateToString(GetStartPageHtml(tab.IsIncognito));
                if (_activeTab == tab) AddressBar.Text = "";
                return;
            }

            tab.IsStartPage = false;
            NavigateWebView(tab.WebView, trimmed);
        }

        private void NavigateWebView(WebView2 webView, string trimmed)
        {
            if (webView.CoreWebView2 == null) return;

            if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                webView.CoreWebView2.Navigate(uri.ToString());
            }
            else if (!trimmed.Contains(' ') && trimmed.Contains('.'))
            {
                webView.CoreWebView2.Navigate($"https://{trimmed}");
            }
            else
            {
                var engine = GetSearchEngineConfig();
                webView.CoreWebView2.Navigate(string.Format(engine.SearchTemplate, Uri.EscapeDataString(trimmed)));
            }
        }

        private async void ToggleSplitView_Click(object sender, RoutedEventArgs e)
        {
            _isSplitViewOpen = !_isSplitViewOpen;

            if (_isSplitViewOpen)
            {
                SplitColumn.Width = new GridLength(1, GridUnitType.Star);
                SplitDivider.Visibility = Visibility.Visible;
                SplitContainer.Visibility = Visibility.Visible;
                SplitViewButton.Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248));

                if (_splitWebView == null)
                {
                    _splitWebView = new WebView2
                    {
                        DefaultBackgroundColor = System.Drawing.Color.FromArgb(20, 20, 23)
                    };
                    SplitWebViewHost.Children.Add(_splitWebView);

                    try
                    {
                        var env = await GetEnvironmentAsync();
                        await _splitWebView.EnsureCoreWebView2Async(env);
                        AttachAdBlock(_splitWebView);
                        _splitWebView.CoreWebView2.SourceChanged += (s, args) =>
                        {
                            SplitAddressBar.Text = _splitWebView.Source?.ToString() ?? "";
                        };
                        _splitWebView.CoreWebView2.Navigate("https://www.google.com");
                    }
                    catch { }
                }
            }
            else
            {
                SplitColumn.Width = new GridLength(0);
                SplitDivider.Visibility = Visibility.Collapsed;
                SplitContainer.Visibility = Visibility.Collapsed;
                SplitViewButton.Foreground = new SolidColorBrush(Color.FromRgb(212, 212, 216));
            }
        }

        private void SplitAddressBar_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && _splitWebView != null)
            {
                NavigateWebView(_splitWebView, SplitAddressBar.Text.Trim());
                Keyboard.ClearFocus();
            }
        }

        private async void SleepInactiveTabs_Click(object sender, RoutedEventArgs e)
        {
            int count = 0;
            foreach (var t in _tabs)
            {
                if (t != _activeTab && !t.IsSleeping && t.WebView.CoreWebView2 != null)
                {
                    try
                    {
                        bool ok = await t.WebView.CoreWebView2.TrySuspendAsync();
                        if (ok)
                        {
                            t.IsSleeping = true;
                            t.TabElement.Opacity = 0.5;
                            count++;
                        }
                    }
                    catch { }
                }
            }
            UpdateRamDisplay();
            ShowToast(count > 0 ? $"⚡ {count} arka plan sekmesi uyutuldu." : "Uyutulacak arka plan sekmesi yok.");
        }

        private async void TakeScreenshot_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab?.WebView.CoreWebView2 == null) return;

            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                    "Pusula_EkranGoruntuleri");
                Directory.CreateDirectory(dir);

                string file = Path.Combine(dir, $"Pusula_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                using (var fs = new FileStream(file, FileMode.Create, FileAccess.Write))
                {
                    await _activeTab.WebView.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
                }

                ShowToast($"📷 Kaydedildi: Resimler\\Pusula_EkranGoruntuleri\\{Path.GetFileName(file)}");
            }
            catch (Exception ex)
            {
                ShowToast($"Ekran görüntüsü alınamadı: {ex.Message}");
            }
        }

        private void UpdateShieldVisual()
        {
            ShieldButton.Foreground = _adBlockEnabled
                ? new SolidColorBrush(Color.FromRgb(56, 189, 248))
                : new SolidColorBrush(Color.FromRgb(113, 113, 122));
            ShieldButton.ToolTip = _adBlockEnabled
                ? "Pusula Kalkanı (Reklam & İzleyici Engelleyici: Açık)"
                : "Pusula Kalkanı (Kapalı)";
        }

        private void ToggleAdBlock_Click(object sender, RoutedEventArgs e)
        {
            _adBlockEnabled = !_adBlockEnabled;
            UpdateShieldVisual();
        }

        private async void ToggleForceDark_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null || _activeTab.IsStartPage || _activeTab.WebView.CoreWebView2 == null) return;
            _activeTab.ForceDarkMode = !_activeTab.ForceDarkMode;
            await ApplyForceDarkCssAsync(_activeTab.WebView, _activeTab.ForceDarkMode);
            UpdateDarkModeButton();
        }

        private static async Task ApplyForceDarkCssAsync(WebView2 webView, bool enable)
        {
            string script = enable
                ? @"(() => {
                    if (document.getElementById('pusula-dark-style')) return;
                    const s = document.createElement('style');
                    s.id = 'pusula-dark-style';
                    s.textContent = 'html { filter: invert(0.92) hue-rotate(180deg) !important; background: #111 !important; } img, video, picture, canvas, iframe { filter: invert(1) hue-rotate(180deg) !important; }';
                    document.head.appendChild(s);
                  })();"
                : @"(() => { const s = document.getElementById('pusula-dark-style'); if (s) s.remove(); })();";

            try { await webView.CoreWebView2.ExecuteScriptAsync(script); }
            catch { }
        }

        private void UpdateDarkModeButton()
        {
            bool active = _activeTab?.ForceDarkMode == true;
            DarkModeButton.Foreground = active
                ? new SolidColorBrush(Color.FromRgb(56, 189, 248))
                : new SolidColorBrush(Color.FromRgb(212, 212, 216));
        }

        private void OpenSidePanel(Border target)
        {
            bool willShow = target.Visibility != Visibility.Visible;
            HistoryPanel.Visibility = Visibility.Collapsed;
            DownloadsPanel.Visibility = Visibility.Collapsed;
            AccountPanel.Visibility = Visibility.Collapsed;
            SettingsPanel.Visibility = Visibility.Collapsed;

            if (willShow)
            {
                target.Visibility = Visibility.Visible;
                if (target == HistoryPanel) RefreshHistoryList();
                if (target == AccountPanel) UpdateAccountUi();
                if (target == SettingsPanel) UpdateZoomText();
            }
        }

        private void ToggleHistory_Click(object sender, RoutedEventArgs e) => OpenSidePanel(HistoryPanel);
        private void ToggleDownloads_Click(object sender, RoutedEventArgs e) => OpenSidePanel(DownloadsPanel);
        private void ToggleAccount_Click(object sender, RoutedEventArgs e) => OpenSidePanel(AccountPanel);
        private void ToggleSettings_Click(object sender, RoutedEventArgs e) => OpenSidePanel(SettingsPanel);

        private void HandleDownloadStarting(CoreWebView2DownloadStartingEventArgs e)
        {
            e.Handled = true;
            var op = e.DownloadOperation;
            string path = e.ResultFilePath;
            string name = Path.GetFileName(path);

            var item = new DownloadItem
            {
                FileName = string.IsNullOrWhiteSpace(name) ? "Dosya" : name,
                FilePath = path,
                Operation = op,
                StatusText = "İndiriliyor..."
            };

            Dispatcher.Invoke(() =>
            {
                _downloads.Insert(0, item);
                EmptyDownloadsText.Visibility = Visibility.Collapsed;
                HistoryPanel.Visibility = Visibility.Collapsed;
                AccountPanel.Visibility = Visibility.Collapsed;
                SettingsPanel.Visibility = Visibility.Collapsed;
                DownloadsPanel.Visibility = Visibility.Visible;
                UpdateDownloadsButtonIndicator();
            });

            op.BytesReceivedChanged += (s, args) =>
            {
                Dispatcher.Invoke(() =>
                {
                    double received = op.BytesReceived;
                    if (op.TotalBytesToReceive.HasValue && op.TotalBytesToReceive.Value > 0)
                    {
                        double total = op.TotalBytesToReceive.Value;
                        double pct = Math.Min(100, (received / total) * 100.0);
                        item.IsIndeterminate = false;
                        item.Progress = pct;
                        item.StatusText = $"%{pct:0} — {FormatBytes(received)} / {FormatBytes(total)}";
                    }
                    else
                    {
                        item.IsIndeterminate = true;
                        item.StatusText = $"İndiriliyor... {FormatBytes(received)}";
                    }
                });
            };

            op.StateChanged += (s, args) =>
            {
                Dispatcher.Invoke(() =>
                {
                    if (op.State == CoreWebView2DownloadState.Completed)
                    {
                        item.IsInProgress = false;
                        item.IsCompleted = true;
                        item.Progress = 100;
                        item.StatusText = $"Tamamlandı ({FormatBytes(op.BytesReceived)})";
                    }
                    else if (op.State == CoreWebView2DownloadState.Interrupted)
                    {
                        item.IsInProgress = false;
                        item.IsCompleted = false;
                        item.StatusText = op.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled
                            ? "İptal edildi"
                            : "İndirme kesildi";
                    }
                    UpdateDownloadsButtonIndicator();
                });
            };
        }

        private void UpdateDownloadsButtonIndicator()
        {
            bool hasActive = _downloads.Any(d => d.IsInProgress);
            DownloadsButton.Foreground = hasActive
                ? new SolidColorBrush(Color.FromRgb(56, 189, 248))
                : new SolidColorBrush(Color.FromRgb(212, 212, 216));
        }

        private static string FormatBytes(double bytes)
        {
            string[] units = { "B", "KB", "MB", "GB" };
            int i = 0;
            while (bytes >= 1024 && i < units.Length - 1) { bytes /= 1024; i++; }
            return $"{bytes:0.##} {units[i]}";
        }

        private void ClearDownloads_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _downloads.Where(d => !d.IsInProgress).ToList()) _downloads.Remove(item);
            EmptyDownloadsText.Visibility = _downloads.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void CancelDownload_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is DownloadItem item && item.IsInProgress)
                item.Operation?.Cancel();
        }

        private void OpenDownloadFile_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is DownloadItem item && File.Exists(item.FilePath))
            {
                try { Process.Start(new ProcessStartInfo(item.FilePath) { UseShellExecute = true }); }
                catch (Exception ex) { ShowToast($"Dosya açılamadı: {ex.Message}"); }
            }
        }

        private void OpenDownloadFolder_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is DownloadItem item && File.Exists(item.FilePath))
            {
                try { Process.Start("explorer.exe", $"/select,\"{item.FilePath}\""); }
                catch { }
            }
        }

        private void ActivateTab(BrowserTab tab)
        {
            _activeTab = tab;

            if (tab.IsSleeping)
            {
                tab.IsSleeping = false;
                tab.TabElement.Opacity = 1.0;
                try { tab.WebView.CoreWebView2?.Resume(); } catch { }
            }

            foreach (var t in _tabs)
            {
                bool isActive = t == tab;
                t.WebView.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
                t.TabElement.Background = isActive
                    ? (t.IsIncognito ? new SolidColorBrush(Color.FromRgb(46, 16, 101)) : new SolidColorBrush(Color.FromRgb(32, 32, 36)))
                    : Brushes.Transparent;
                t.TitleText.Foreground = isActive
                    ? Brushes.White
                    : new SolidColorBrush(Color.FromRgb(161, 161, 170));
            }

            AddressBar.Text = tab.IsStartPage ? "" : (tab.WebView.Source?.ToString() ?? string.Empty);
            UpdateLoadingUi(tab.IsLoading);
            UpdateBookmarkIcon();
            UpdateDarkModeButton();
            UpdateMuteButton();
            UpdateZoomText();
        }

        private void CloseTab(BrowserTab tab)
        {
            if (!tab.IsIncognito && !tab.IsStartPage)
            {
                string? url = tab.WebView.Source?.ToString();
                if (!string.IsNullOrWhiteSpace(url) && url.StartsWith("http"))
                    _closedTabs.Push(url);
            }

            int index = _tabs.IndexOf(tab);
            _tabs.Remove(tab);
            TabStripPanel.Children.Remove(tab.TabElement);
            WebViewHost.Children.Remove(tab.WebView);
            tab.WebView.Dispose();

            if (_tabs.Count == 0) { Close(); return; }

            if (_activeTab == tab)
                ActivateTab(_tabs[Math.Min(index, _tabs.Count - 1)]);
        }

        private void UpdateLoadingUi(bool isLoading)
        {
            LoadingBar.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
            ReloadStopButton.Content = isLoading ? "✕" : "↻";
            ReloadStopButton.ToolTip = isLoading ? "Durdur" : "Yenile (F5)";
        }

        private void UpdateBookmarkIcon()
        {
            string? url = _activeTab?.IsStartPage == true ? null : _activeTab?.WebView.Source?.ToString();
            bool isBookmarked = !string.IsNullOrEmpty(url) && _bookmarks.Any(b => b.Url == url);

            BookmarkButton.Content = isBookmarked ? "★" : "☆";
            BookmarkButton.Foreground = isBookmarked
                ? new SolidColorBrush(Color.FromRgb(250, 204, 21))
                : new SolidColorBrush(Color.FromRgb(212, 212, 216));
        }

        private void RenderBookmarksBar()
        {
            BookmarksPanel.Children.Clear();
            BookmarksBarContainer.Visibility = _bookmarks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            foreach (var bm in _bookmarks)
            {
                var btn = new Button
                {
                    Content = bm.Title.Length > 22 ? bm.Title[..22] + "…" : bm.Title,
                    ToolTip = $"{bm.Title}\n{bm.Url}\n(Silmek için sağ tıklayın)",
                    Background = Brushes.Transparent,
                    Foreground = new SolidColorBrush(Color.FromRgb(212, 212, 216)),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(8, 3, 8, 3),
                    Margin = new Thickness(0, 0, 4, 0),
                    FontSize = 11.5,
                    Cursor = Cursors.Hand
                };

                btn.Click += (s, e) => { if (_activeTab != null) NavigateTab(_activeTab, bm.Url); };
                btn.MouseRightButtonUp += (s, e) =>
                {
                    _bookmarks.Remove(bm);
                    SaveBookmarks();
                    RenderBookmarksBar();
                    UpdateBookmarkIcon();
                    UpdateAccountUi();
                };

                BookmarksPanel.Children.Add(btn);
            }
        }

        private void ToggleBookmark_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null || _activeTab.IsStartPage) return;
            string? url = _activeTab.WebView.Source?.ToString();
            if (string.IsNullOrWhiteSpace(url)) return;

            var existing = _bookmarks.FirstOrDefault(b => b.Url == url);
            if (existing != null)
            {
                _bookmarks.Remove(existing);
            }
            else
            {
                string title = _activeTab.WebView.CoreWebView2?.DocumentTitle ?? url;
                if (string.IsNullOrWhiteSpace(title)) title = url;
                _bookmarks.Add(new BookmarkItem { Title = title, Url = url });
            }

            SaveBookmarks();
            RenderBookmarksBar();
            UpdateBookmarkIcon();
            UpdateAccountUi();
        }

        private void AddHistoryEntry(string title, string url)
        {
            if (_history.Count > 0 && _history[0].Url == url) return;
            _history.Insert(0, new HistoryItem { Title = title, Url = url, VisitedAt = DateTime.Now });
            SaveHistory();
            if (HistoryPanel.Visibility == Visibility.Visible) RefreshHistoryList();
        }

        private void RefreshHistoryList()
        {
            string filter = HistorySearchBox.Text.Trim().ToLowerInvariant();
            HistoryList.ItemsSource = string.IsNullOrEmpty(filter)
                ? _history.ToList()
                : _history.Where(h =>
                    h.Title.ToLowerInvariant().Contains(filter) ||
                    h.Url.ToLowerInvariant().Contains(filter)).ToList();
        }

        private void ClearHistory_Click(object sender, RoutedEventArgs e)
        {
            _history.Clear();
            SaveHistory();
            RefreshHistoryList();
            UpdateAccountUi();
        }

        private void HistorySearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshHistoryList();

        private void HistoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (HistoryList.SelectedItem is HistoryItem item && _activeTab != null)
            {
                NavigateTab(_activeTab, item.Url);
                HistoryList.SelectedItem = null;
            }
        }

        private void AddressBar_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && _activeTab != null)
            {
                NavigateTab(_activeTab, AddressBar.Text);
                Keyboard.ClearFocus();
            }
        }

        private void AddressBar_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => AddressBar.SelectAll();

        private void AddressBar_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!AddressBar.IsKeyboardFocusWithin)
            {
                e.Handled = true;
                AddressBar.Focus();
            }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

            if (ctrl && shift && e.Key == Key.T)
            {
                if (_closedTabs.Count > 0) AddNewTab(_closedTabs.Pop(), false);
                e.Handled = true;
            }
            else if (ctrl && shift && e.Key == Key.N) { AddNewTab(HomeUrl, true); e.Handled = true; }
            else if (ctrl && e.Key == Key.T) { AddNewTab(HomeUrl, false); e.Handled = true; }
            else if (ctrl && e.Key == Key.W && _activeTab != null) { CloseTab(_activeTab); e.Handled = true; }
            else if (ctrl && e.Key == Key.L) { AddressBar.Focus(); AddressBar.SelectAll(); e.Handled = true; }
            else if (ctrl && e.Key == Key.H) { OpenSidePanel(HistoryPanel); e.Handled = true; }
            else if (ctrl && e.Key == Key.J) { OpenSidePanel(DownloadsPanel); e.Handled = true; }
            else if (ctrl && e.Key == Key.D) { ToggleBookmark_Click(sender, e); e.Handled = true; }
            else if (ctrl && e.Key == Key.M) { ToggleMuteTab_Click(sender, e); e.Handled = true; }
            else if (ctrl && (e.Key == Key.OemPlus || e.Key == Key.Add)) { AdjustZoom(0.1); e.Handled = true; }
            else if (ctrl && (e.Key == Key.OemMinus || e.Key == Key.Subtract)) { AdjustZoom(-0.1); e.Handled = true; }
            else if (ctrl && (e.Key == Key.D0 || e.Key == Key.NumPad0)) { ResetZoom(); e.Handled = true; }
            else if (e.Key == Key.F5 || (ctrl && e.Key == Key.R)) { _activeTab?.WebView.Reload(); e.Handled = true; }
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab?.WebView.CanGoBack == true) _activeTab.WebView.GoBack();
        }

        private void Forward_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab?.WebView.CanGoForward == true) _activeTab.WebView.GoForward();
        }

        private void ReloadStop_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null) return;
            if (_activeTab.IsLoading) _activeTab.WebView.Stop();
            else _activeTab.WebView.Reload();
        }

        private void Home_Click(object sender, RoutedEventArgs e) { if (_activeTab != null) NavigateTab(_activeTab, HomeUrl); }
        private void NewTab_Click(object sender, RoutedEventArgs e) => AddNewTab(HomeUrl, false);
        private void NewIncognitoTab_Click(object sender, RoutedEventArgs e) => AddNewTab(HomeUrl, true);

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void MaxRestore_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            bool isMax = WindowState == WindowState.Maximized;
            MaxRestoreButton.Content = isMax ? "❐" : "☐";
            RootGrid.Margin = isMax ? new Thickness(7) : new Thickness(0);
        }
    }
}

