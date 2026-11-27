using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GameReaderCommon;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SimHub.Plugins;

namespace Agy.AMS2SpRecorder
{
    public class SpRecorderSettings
    {
        public bool Enabled { get; set; }
        public string RaceMgrUrl { get; set; }
        public string SessionName { get; set; }
        public string JwtToken { get; set; }
        public string ProxyCookie { get; set; }
        public string Username { get; set; }
        public string IngestToken { get; set; }
        public string BackupFile { get; set; }

        public SpRecorderSettings()
        {
            Enabled = true;
            RaceMgrUrl = "https://race.fatguy.synology.me:4931";
            SessionName = "Single Player";
            JwtToken = "";
            ProxyCookie = "";
            Username = "";
            IngestToken = "";
            BackupFile = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "Automobilista 2",
                "ams2_sp_stats_data.json");
        }
    }

    [PluginName("AGY AMS2 Single Player Recorder")]
    [PluginAuthor("Antigravity")]
    [PluginDescription("Records single-player AMS2 qualifying and race laps from SimHub shared memory and uploads them to Race Manager.")]
    public class AgyAMS2SpRecorderPlugin : IPlugin, IDataPlugin, IWPFSettingsV2
    {
        public PluginManager PluginManager { get; set; }
        public ImageSource PictureIcon { get { return null; } }
        public string LeftMenuTitle { get { return "AGY SP Recorder"; } }

        private static readonly HttpClient Http = new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(15) };
        private SpRecorderSettings _settings = new SpRecorderSettings();

        private string _activeStage = null; // "Qualifying1" or "Race1"
        private DateTime _stageStartedAt;
        private string _trackId = "";
        private string _carClass = "";
        private readonly Dictionary<string, DriverRecord> _drivers = new Dictionary<string, DriverRecord>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, object> _pendingQualifying = null;
        private string _lastStatus = "Idle";

        private class DriverRecord
        {
            public string Name;
            public bool IsPlayer;
            public string Car;
            public int ParticipantId;
            public int LastRecordedLap;
            public int FinalPosition;
            public int BestLapMs;
            public int BestS1Ms;
            public int BestS2Ms;
            public int BestS3Ms;
            public int TotalTimeMs;
            public string State = "Finished";
            public readonly List<Dictionary<string, object>> Laps = new List<Dictionary<string, object>>();
        }

        public void Init(PluginManager pluginManager)
        {
            _settings = this.ReadCommonSettings("GeneralSettings", () => new SpRecorderSettings());
        }

        public void End(PluginManager pluginManager)
        {
            FlushRaceIfReady();
            this.SaveCommonSettings("GeneralSettings", _settings);
        }

        public Control GetWPFSettingsControl(PluginManager pluginManager)
        {
            return new SpRecorderSettingsControl(this, _settings, () => this.SaveCommonSettings("GeneralSettings", _settings), () => _lastStatus);
        }

        private static string MapStage(string sessionType)
        {
            if (string.IsNullOrEmpty(sessionType)) return null;
            string s = sessionType.Trim();
            if (s.IndexOf("Qual", StringComparison.OrdinalIgnoreCase) >= 0) return "Qualifying1";
            if (s.IndexOf("Race", StringComparison.OrdinalIgnoreCase) >= 0) return "Race1";
            return null;
        }

        private static int ToMs(double? seconds)
        {
            if (!seconds.HasValue || seconds.Value <= 0) return 0;
            return (int)Math.Round(seconds.Value * 1000.0);
        }

        private static int ToMs(TimeSpan ts)
        {
            if (ts <= TimeSpan.Zero) return 0;
            return (int)Math.Round(ts.TotalMilliseconds);
        }

        private void ResetStage(string newStage, StatusDataBase nd)
        {
            _activeStage = newStage;
            _stageStartedAt = DateTime.Now;
            _trackId = nd != null && !string.IsNullOrEmpty(nd.TrackId) ? nd.TrackId : (nd != null && nd.TrackCode != null ? nd.TrackCode : "");
            _carClass = nd != null && nd.CarClass != null ? nd.CarClass : "";
            _drivers.Clear();
            _lastStatus = "Recording " + newStage + "...";
        }

        private Dictionary<string, object> BuildStageRecord()
        {
            var driversList = new List<Dictionary<string, object>>();
            var resultsList = new List<Dictionary<string, object>>();

            var sorted = new List<DriverRecord>(_drivers.Values);
            sorted.Sort((a, b) =>
            {
                int pa = a.FinalPosition > 0 ? a.FinalPosition : 9999;
                int pb = b.FinalPosition > 0 ? b.FinalPosition : 9999;
                int cmp = pa.CompareTo(pb);
                return cmp != 0 ? cmp : b.Laps.Count.CompareTo(a.Laps.Count);
            });

            foreach (var d in sorted)
            {
                driversList.Add(new Dictionary<string, object>
                {
                    { "participantid", d.ParticipantId },
                    { "name", d.Name },
                    { "is_player", d.IsPlayer },
                    { "car", d.Car },
                    { "laps", d.Laps },
                    { "best_s1", d.BestS1Ms > 0 ? (object)d.BestS1Ms : null },
                    { "best_s2", d.BestS2Ms > 0 ? (object)d.BestS2Ms : null },
                    { "best_s3", d.BestS3Ms > 0 ? (object)d.BestS3Ms : null },
                    { "final_position", d.FinalPosition > 0 ? (object)d.FinalPosition : null },
                    { "state", d.State },
                });

                resultsList.Add(new Dictionary<string, object>
                {
                    { "position", d.FinalPosition > 0 ? (object)d.FinalPosition : null },
                    { "refid", d.IsPlayer ? 1 : 0 },
                    { "participantid", d.ParticipantId },
                    { "name", d.Name },
                    { "is_player", d.IsPlayer },
                    { "best_lap_time", d.BestLapMs > 0 ? (object)d.BestLapMs : null },
                    { "total_time", d.TotalTimeMs > 0 ? (object)d.TotalTimeMs : null },
                    { "laps_complete", d.Laps.Count },
                    { "state", d.State },
                });
            }

            return new Dictionary<string, object>
            {
                { "uid", _stageStartedAt.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) },
                { "stage", _activeStage },
                { "started_at", _stageStartedAt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) },
                { "finished_at", DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) },
                { "attrs", new Dictionary<string, object> { { "TrackId", _trackId }, { "CarClass", _carClass } } },
                { "drivers", driversList },
                { "results", resultsList },
            };
        }

        private bool HasDrivenLaps()
        {
            foreach (var d in _drivers.Values)
            {
                if (d.Laps.Count > 0) return true;
            }
            return false;
        }

        private void FlushRaceIfReady()
        {
            if (_activeStage == "Qualifying1")
            {
                _pendingQualifying = HasDrivenLaps() ? BuildStageRecord() : null;
                _activeStage = null;
                return;
            }

            if (_activeStage != "Race1" || !HasDrivenLaps())
            {
                _activeStage = null;
                return;
            }

            var raceRecord = BuildStageRecord();
            var sessions = new List<Dictionary<string, object>>();
            if (_pendingQualifying != null) sessions.Add(_pendingQualifying);
            sessions.Add(raceRecord);
            _pendingQualifying = null;
            _activeStage = null;

            var payload = new Dictionary<string, object>
            {
                { "sessionName", string.IsNullOrWhiteSpace(_settings.SessionName) ? "Single Player" : _settings.SessionName.Trim() },
                { "sessions", sessions },
            };

            string json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(payload);
            SaveLocalBackup(sessions);
            Task.Run(() => UploadPayloadAsync(json));
        }

        private void SaveLocalBackup(List<Dictionary<string, object>> newSessions)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(_settings.BackupFile)) return;
                string dir = Path.GetDirectoryName(_settings.BackupFile);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = new Dictionary<string, object>();
                var all = new List<object>();
                if (File.Exists(_settings.BackupFile))
                {
                    var existing = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(_settings.BackupFile, Encoding.UTF8));
                    if (existing != null && existing.ContainsKey("sessions"))
                    {
                        var arr = existing["sessions"] as object[];
                        if (arr != null) all.AddRange(arr);
                    }
                }
                all.AddRange(newSessions);
                root["sessionName"] = string.IsNullOrWhiteSpace(_settings.SessionName) ? "Single Player" : _settings.SessionName.Trim();
                root["sessions"] = all;
                File.WriteAllText(_settings.BackupFile, serializer.Serialize(root), new UTF8Encoding(false));
                _lastStatus = "Saved locally at " + DateTime.Now.ToShortTimeString();
            }
            catch (Exception ex)
            {
                _lastStatus = "Backup error: " + ex.Message;
            }
        }

        private async Task UploadPayloadAsync(string json)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(_settings.RaceMgrUrl)) return;
                string url = _settings.RaceMgrUrl.TrimEnd('/') + "/api/v1/race/ingest";
                using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                    if (!string.IsNullOrWhiteSpace(_settings.ProxyCookie))
                    {
                        req.Headers.TryAddWithoutValidation("Cookie", _settings.ProxyCookie.Trim());
                    }
                    if (!string.IsNullOrWhiteSpace(_settings.JwtToken))
                    {
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.JwtToken.Trim());
                    }
                    if (!string.IsNullOrWhiteSpace(_settings.IngestToken))
                    {
                        req.Headers.Add("X-Ingest-Token", _settings.IngestToken.Trim());
                    }
                    var resp = await Http.SendAsync(req).ConfigureAwait(false);
                    _lastStatus = resp.IsSuccessStatusCode
                        ? "Uploaded to Race Manager (" + DateTime.Now.ToShortTimeString() + ")"
                        : "Upload HTTP " + (int)resp.StatusCode + " (saved locally)";
                }
            }
            catch (Exception ex)
            {
                _lastStatus = "Upload failed (saved locally): " + ex.Message;
            }
        }

        public void DataUpdate(PluginManager pluginManager, ref GameData data)
        {
            if (!_settings.Enabled || data == null || !string.Equals(data.GameName, "Automobilista2", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!data.GameRunning || data.NewData == null)
            {
                if (_activeStage != null) FlushRaceIfReady();
                return;
            }

            var nd = data.NewData;
            string stage = MapStage(nd.SessionTypeName);
            if (stage != _activeStage)
            {
                if (_activeStage != null) FlushRaceIfReady();
                if (stage != null) ResetStage(stage, nd);
            }

            if (_activeStage == null || nd.Opponents == null) return;

            // Skip multiplayer sessions (more than 1 human player) so nas ams2_stats stays authoritative
            int players = 0;
            for (int i = 0; i < nd.Opponents.Count; i++)
            {
                if (nd.Opponents[i] != null && nd.Opponents[i].IsPlayer) players++;
            }
            if (players > 1)
            {
                _activeStage = null;
                _drivers.Clear();
                return;
            }

            for (int i = 0; i < nd.Opponents.Count; i++)
            {
                var opp = nd.Opponents[i];
                if (opp == null || string.IsNullOrWhiteSpace(opp.Name)) continue;

                DriverRecord rec;
                if (!_drivers.TryGetValue(opp.Name, out rec))
                {
                    rec = new DriverRecord
                    {
                        Name = opp.Name,
                        IsPlayer = opp.IsPlayer,
                        Car = opp.CarName ?? "",
                        ParticipantId = _drivers.Count,
                    };
                    _drivers[opp.Name] = rec;
                }

                if (opp.Position > 0) rec.FinalPosition = opp.Position;
                rec.State = opp.DidNotFinish == true ? "Retired" : "Finished";

                int bestMs = ToMs(opp.BestLapTime);
                if (bestMs > 0 && (rec.BestLapMs == 0 || bestMs < rec.BestLapMs)) rec.BestLapMs = bestMs;

                int bs1 = ToMs(opp.BestSector1);
                int bs2 = ToMs(opp.BestSector2);
                int bs3 = ToMs(opp.BestSector3);
                if (bs1 > 0 && (rec.BestS1Ms == 0 || bs1 < rec.BestS1Ms)) rec.BestS1Ms = bs1;
                if (bs2 > 0 && (rec.BestS2Ms == 0 || bs2 < rec.BestS2Ms)) rec.BestS2Ms = bs2;
                if (bs3 > 0 && (rec.BestS3Ms == 0 || bs3 < rec.BestS3Ms)) rec.BestS3Ms = bs3;

                int completedLap = opp.CurrentLap.HasValue && opp.CurrentLap.Value > 1 ? opp.CurrentLap.Value - 1 : 0;
                int lastMs = ToMs(opp.LastLapTime);
                if (completedLap > rec.LastRecordedLap && lastMs > 0)
                {
                    rec.LastRecordedLap = completedLap;
                    rec.TotalTimeMs += lastMs;
                    int ls1 = ToMs(opp.LastLapSector1);
                    int ls2 = ToMs(opp.LastLapSector2);
                    int ls3 = ToMs(opp.LastLapSector3);
                    rec.Laps.Add(new Dictionary<string, object>
                    {
                        { "lap", completedLap },
                        { "time", lastMs },
                        { "s1", ls1 > 0 ? (object)ls1 : null },
                        { "s2", ls2 > 0 ? (object)ls2 : null },
                        { "s3", ls3 > 0 ? (object)ls3 : null },
                        { "valid", opp.LapValid },
                        { "position", opp.Position > 0 ? (object)opp.Position : null },
                    });
                    _lastStatus = "Recording " + _activeStage + " (" + _drivers.Count + " cars, lap " + completedLap + ")";
                }
            }
        }
    }

    internal class SpRecorderSettingsControl : UserControl
    {
        public SpRecorderSettingsControl(AgyAMS2SpRecorderPlugin plugin, SpRecorderSettings settings, Action save, Func<string> getStatus)
        {
            var panel = new StackPanel { Margin = new Thickness(16) };
            var enabled = new CheckBox { Content = "Record single-player AMS2 races", IsChecked = settings.Enabled, Margin = new Thickness(0, 0, 0, 10) };
            enabled.Checked += (s, e) => { settings.Enabled = true; save(); };
            enabled.Unchecked += (s, e) => { settings.Enabled = false; save(); };

            var urlBox = new TextBox { Text = settings.RaceMgrUrl, Margin = new Thickness(0, 2, 0, 8) };
            urlBox.LostFocus += (s, e) => { settings.RaceMgrUrl = urlBox.Text.Trim(); save(); };

            var sessionBox = new TextBox { Text = settings.SessionName, Margin = new Thickness(0, 2, 0, 8) };
            sessionBox.LostFocus += (s, e) => { settings.SessionName = sessionBox.Text.Trim(); save(); };

            var tokenBox = new TextBox { Text = settings.IngestToken, Margin = new Thickness(0, 2, 0, 12) };
            tokenBox.LostFocus += (s, e) => { settings.IngestToken = tokenBox.Text.Trim(); save(); };

            var authLabel = new TextBlock
            {
                Text = string.IsNullOrEmpty(settings.JwtToken) ? "Not signed in" : ("Signed in as " + (string.IsNullOrEmpty(settings.Username) ? "user" : settings.Username)),
                Margin = new Thickness(0, 0, 0, 8)
            };

            var signInBtn = new Button { Content = "Sign in to Race Manager (Popup Browser)", Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Left };
            signInBtn.Click += async (s, e) =>
            {
                signInBtn.IsEnabled = false;
                try
                {
                    string baseUrl = settings.RaceMgrUrl.TrimEnd('/');
                    string callback = "http://127.0.0.1/callback";
                    string authUrl = baseUrl + "/simhub-auth?callback=" + Uri.EscapeDataString(callback);
                    string userDataDir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "SimHub", "AgySpRecorderWebView2");

                    var wv = new WebView2();
                    var popup = new Window
                    {
                        Title = "Sign in to Race Manager",
                        Width = 540,
                        Height = 720,
                        WindowStartupLocation = WindowStartupLocation.CenterScreen,
                        Content = wv
                    };

                    bool completed = false;
                    wv.NavigationStarting += async (ns, ne) =>
                    {
                        if (completed || ne.Uri == null || !ne.Uri.StartsWith(callback, StringComparison.OrdinalIgnoreCase))
                        {
                            return;
                        }
                        ne.Cancel = true;
                        completed = true;

                        var query = ParseQuery(new Uri(ne.Uri).Query);
                        string token = query.ContainsKey("token") ? query["token"] : "";
                        string user = query.ContainsKey("user") ? query["user"] : "";

                        var cookies = await wv.CoreWebView2.CookieManager.GetCookiesAsync(baseUrl);
                        var cookiePairs = new List<string>();
                        if (cookies != null)
                        {
                            foreach (var c in cookies)
                            {
                                cookiePairs.Add(c.Name + "=" + c.Value);
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(token))
                        {
                            settings.JwtToken = token;
                            settings.ProxyCookie = string.Join("; ", cookiePairs.ToArray());
                            settings.Username = user;
                            save();
                            authLabel.Text = "Signed in as " + (string.IsNullOrEmpty(user) ? "user" : user);
                        }
                        popup.Close();
                    };

                    popup.Show();
                    var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
                    await wv.EnsureCoreWebView2Async(env);
                    wv.CoreWebView2.Navigate(authUrl);
                }
                catch (Exception ex)
                {
                    authLabel.Text = "Sign-in failed: " + ex.Message;
                }
                finally
                {
                    signInBtn.IsEnabled = true;
                }
            };

            var statusLabel = new TextBlock { Text = "Status: " + getStatus(), Margin = new Thickness(0, 12, 0, 0) };
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (ts, te) => { statusLabel.Text = "Status: " + getStatus(); };
            Loaded += (ls, le) => timer.Start();
            Unloaded += (us, ue) => timer.Stop();

            panel.Children.Add(enabled);
            panel.Children.Add(new TextBlock { Text = "Race Manager URL:" });
            panel.Children.Add(urlBox);
            panel.Children.Add(new TextBlock { Text = "Target Session Name:" });
            panel.Children.Add(sessionBox);
            panel.Children.Add(new TextBlock { Text = "Optional X-Ingest-Token:" });
            panel.Children.Add(tokenBox);
            panel.Children.Add(authLabel);
            panel.Children.Add(signInBtn);
            panel.Children.Add(statusLabel);
            Content = panel;
        }

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(query)) return dict;
            string q = query.StartsWith("?") ? query.Substring(1) : query;
            foreach (string part in q.Split('&'))
            {
                if (string.IsNullOrEmpty(part)) continue;
                int eq = part.IndexOf('=');
                if (eq < 0) continue;
                string k = Uri.UnescapeDataString(part.Substring(0, eq).Replace('+', ' '));
                string v = Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' '));
                dict[k] = v;
            }
            return dict;
        }
    }
}
