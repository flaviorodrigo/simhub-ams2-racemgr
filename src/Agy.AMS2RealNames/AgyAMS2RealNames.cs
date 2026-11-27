using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using GameReaderCommon;
using SimHub.Plugins;

namespace Agy.AMS2RealNames
{
    [PluginName("AGY AMS2 Real Pilot Names")]
    [PluginAuthor("Antigravity")]
    [PluginDescription("Translates AMS2 Multiplayer default AI names and car numbers into real drivers matching each car sub-model (M1/M2/M3) and skill tier without duplicates across all SimHub leaderboards and overlays.")]
    public class AgyAMS2RealNamesPlugin : IPlugin, IDataPlugin
    {
        public PluginManager PluginManager { get; set; }
        private const bool ShowLevelTag = false;
        private bool _reordered = false;
        private readonly string[] _posLevels = new string[65];

        private class RealPilot
        {
            public string Name;
            public string CarNo;
            public double Score;
        }

        private struct SkillOverride
        {
            public double? Race;
            public double? Quali;
        }

        private static readonly Regex AiSuffixRegex = new Regex(@"\s*\((AI|KI)\)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex VariantSuffixRegex = new Regex(@"\s*-\s*(Low Downforce|High Downforce|Short Oval|Speedway|Superspeedway)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Dictionary<string, int> GenericLevelMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> DirectMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, List<RealPilot>> ModelRosterMap = new Dictionary<string, List<RealPilot>>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, List<RealPilot>> ClassRosterMap = new Dictionary<string, List<RealPilot>>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> CarNoMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, double> QualiBaseMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, SkillOverride> TrackSkillMap = new Dictionary<string, SkillOverride>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, List<RealPilot>> SortedRosterCache = new Dictionary<string, List<RealPilot>>(StringComparer.OrdinalIgnoreCase);

        static AgyAMS2RealNamesPlugin()
        {
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("AgyAMS2RealNames.dat"))
                {
                    if (s != null)
                    {
                        using (var sr = new StreamReader(s, Encoding.UTF8))
                        {
                            string line;
                            while ((line = sr.ReadLine()) != null)
                            {
                                string[] parts = line.Split('\t');
                                if (parts.Length >= 3)
                                {
                                    if (parts[0] == "L")
                                    {
                                        int lv;
                                        if (int.TryParse(parts[2], out lv)) GenericLevelMap[parts[1]] = lv;
                                    }
                                    else if (parts[0] == "D" && parts.Length >= 4 && !string.IsNullOrWhiteSpace(parts[1]) && !string.IsNullOrWhiteSpace(parts[2]) && !string.IsNullOrWhiteSpace(parts[3]))
                                    {
                                        DirectMap[parts[1].Trim() + "|" + parts[2].Trim()] = parts[3].Trim();
                                    }
                                    else if (parts[0] == "M" && parts.Length >= 5)
                                    {
                                        List<RealPilot> list;
                                        if (!ModelRosterMap.TryGetValue(parts[1], out list))
                                        {
                                            list = new List<RealPilot>();
                                            ModelRosterMap[parts[1]] = list;
                                        }
                                        double sc = 0.85;
                                        double.TryParse(parts[4], System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out sc);
                                        list.Add(new RealPilot { Name = parts[2], CarNo = parts[3], Score = sc });
                                    }
                                    else if (parts[0] == "R" && parts.Length >= 5)
                                    {
                                        List<RealPilot> list;
                                        if (!ClassRosterMap.TryGetValue(parts[1], out list))
                                        {
                                            list = new List<RealPilot>();
                                            ClassRosterMap[parts[1]] = list;
                                        }
                                        double sc = 0.85;
                                        double.TryParse(parts[4], System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out sc);
                                        list.Add(new RealPilot { Name = parts[2], CarNo = parts[3], Score = sc });
                                    }
                                    else if (parts[0] == "C")
                                    {
                                        CarNoMap[parts[1]] = parts[2];
                                    }
                                    else if (parts[0] == "Q" && parts.Length >= 4)
                                    {
                                        double qs;
                                        if (double.TryParse(parts[3], System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out qs))
                                        {
                                            QualiBaseMap[parts[1] + "|" + parts[2]] = qs;
                                        }
                                    }
                                    else if (parts[0] == "T" && parts.Length >= 6)
                                    {
                                        double rs = 0, qs = 0;
                                        bool hasR = !string.IsNullOrEmpty(parts[4]) && double.TryParse(parts[4], System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out rs);
                                        bool hasQ = !string.IsNullOrEmpty(parts[5]) && double.TryParse(parts[5], System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out qs);
                                        if (hasR || hasQ)
                                        {
                                            TrackSkillMap[parts[1] + "|" + parts[2] + "|" + parts[3]] = new SkillOverride
                                            {
                                                Race = hasR ? (double?)rs : null,
                                                Quali = hasQ ? (double?)qs : null
                                            };
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        public void Init(PluginManager pluginManager)
        {
            for (int i = 1; i <= 64; i++)
            {
                int idx = i;
                string propName = "PosLevel" + (idx < 10 ? "0" : "") + idx;
                this.AttachDelegate(propName, () => _posLevels[idx] ?? "");
            }
        }

        public void End(PluginManager pluginManager) { }

        private void EnsureBeforeGarySwallow(PluginManager pm)
        {
            if (_reordered || pm == null) return;
            _reordered = true;
            try
            {
                var f = typeof(PluginManager).GetField("plugins", BindingFlags.NonPublic | BindingFlags.Instance);
                if (f != null)
                {
                    var list = f.GetValue(pm) as IList;
                    if (list != null)
                    {
                        int myIdx = -1, gsIdx = -1;
                        for (int i = 0; i < list.Count; i++)
                        {
                            var item = list[i];
                            var pProp = item.GetType().GetProperty("Instance");
                            var inst = pProp != null ? pProp.GetValue(item, null) : null;
                            if (inst == this) myIdx = i;
                            else if (inst != null && inst.GetType().FullName.IndexOf("GarySwallow", StringComparison.OrdinalIgnoreCase) >= 0) gsIdx = i;
                        }
                        if (myIdx > gsIdx && gsIdx >= 0)
                        {
                            var me = list[myIdx];
                            list.RemoveAt(myIdx);
                            list.Insert(gsIdx, me);
                        }
                    }
                }
            }
            catch { }
        }

        private static string NormalizeClass(string carClass)
        {
            if (string.IsNullOrEmpty(carClass)) return "";
            if (carClass.EndsWith("_LD", StringComparison.OrdinalIgnoreCase) ||
                carClass.EndsWith("_HD", StringComparison.OrdinalIgnoreCase) ||
                carClass.EndsWith("_SO", StringComparison.OrdinalIgnoreCase) ||
                carClass.EndsWith("_SS", StringComparison.OrdinalIgnoreCase) ||
                carClass.EndsWith("_SW", StringComparison.OrdinalIgnoreCase))
            {
                return carClass.Substring(0, carClass.Length - 3);
            }
            return carClass;
        }

        private static string NormalizeCarName(string carName)
        {
            if (string.IsNullOrEmpty(carName)) return "";
            return VariantSuffixRegex.Replace(carName.Trim(), "").Trim();
        }

        private static string GetInitials(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            string[] words = name.Trim().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return "";
            string last = words[words.Length - 1];
            return (last.Length >= 3 ? last.Substring(0, 3) : last).ToUpperInvariant();
        }

        private static RealPilot PickUnusedPilot(List<RealPilot> primaryRoster, List<RealPilot> fallbackRoster, HashSet<string> usedNames)
        {
            if (primaryRoster != null)
            {
                for (int i = 0; i < primaryRoster.Count; i++)
                {
                    if (!usedNames.Contains(primaryRoster[i].Name))
                    {
                        usedNames.Add(primaryRoster[i].Name);
                        return primaryRoster[i];
                    }
                }
            }
            if (fallbackRoster != null)
            {
                for (int i = 0; i < fallbackRoster.Count; i++)
                {
                    if (!usedNames.Contains(fallbackRoster[i].Name))
                    {
                        usedNames.Add(fallbackRoster[i].Name);
                        return fallbackRoster[i];
                    }
                }
            }
            return null;
        }

        private static List<string> ExtractTrackTokens(StatusDataBase nd)
        {
            var tokens = new List<string>();
            if (nd == null) return tokens;
            Action<string> add = t =>
            {
                if (!string.IsNullOrEmpty(t))
                {
                    t = t.Trim();
                    if (t.Length > 0 && !tokens.Contains(t)) tokens.Add(t);
                }
            };
            add(nd.TrackConfig);
            add(nd.TrackCode);
            if (!string.IsNullOrEmpty(nd.TrackId))
            {
                int dash = nd.TrackId.IndexOf('-');
                if (dash >= 0 && dash + 1 < nd.TrackId.Length) add(nd.TrackId.Substring(dash + 1));
                add(nd.TrackId);
            }
            return tokens;
        }

        private static double GetEffectiveScore(RealPilot p, string cClass, List<string> trackTokens)
        {
            double raceScore = p.Score;
            double qualiScore = p.Score;
            double qb;
            if (QualiBaseMap.TryGetValue(cClass + "|" + p.Name, out qb)) qualiScore = qb;

            if (trackTokens != null)
            {
                for (int i = 0; i < trackTokens.Count; i++)
                {
                    SkillOverride ov;
                    if (TrackSkillMap.TryGetValue(cClass + "|" + trackTokens[i] + "|" + p.Name, out ov))
                    {
                        if (ov.Race.HasValue) raceScore = ov.Race.Value;
                        if (ov.Quali.HasValue) qualiScore = ov.Quali.Value;
                        break;
                    }
                }
            }
            return raceScore + qualiScore;
        }

        private static List<RealPilot> GetEffectiveRoster(string cachePrefix, List<RealPilot> roster, string cClass, List<string> trackTokens)
        {
            if (roster == null || roster.Count <= 1) return roster;
            string tKey = (trackTokens != null && trackTokens.Count > 0) ? trackTokens[0] : "";
            string cKey = cachePrefix + "|" + tKey;
            List<RealPilot> cached;
            if (SortedRosterCache.TryGetValue(cKey, out cached)) return cached;

            var sorted = new List<RealPilot>(roster);
            sorted.Sort((a, b) =>
            {
                double sa = GetEffectiveScore(a, cClass, trackTokens);
                double sb = GetEffectiveScore(b, cClass, trackTokens);
                int cmp = sb.CompareTo(sa);
                if (cmp != 0) return cmp;
                return roster.IndexOf(a).CompareTo(roster.IndexOf(b));
            });
            SortedRosterCache[cKey] = sorted;
            return sorted;
        }

        private static Dictionary<string, RealPilot> BuildDynamicSessionMapping(List<Opponent> opponents, string fallbackClass, List<string> trackTokens)
        {
            var mapping = new Dictionary<string, RealPilot>(StringComparer.OrdinalIgnoreCase);
            if (opponents == null || opponents.Count == 0) return mapping;

            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var aiEntries = new List<KeyValuePair<string, string>>();
            var seenEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < opponents.Count; i++)
            {
                var opp = opponents[i];
                if (opp == null || string.IsNullOrEmpty(opp.Name)) continue;
                string rawName = AiSuffixRegex.Replace(opp.Name, "").Trim();
                string cClass = NormalizeClass(!string.IsNullOrEmpty(opp.CarClass) ? opp.CarClass : fallbackClass);

                string directTarget;
                if (!string.IsNullOrEmpty(cClass) && DirectMap.TryGetValue(cClass + "|" + rawName, out directTarget))
                {
                    string carNo = null;
                    CarNoMap.TryGetValue(cClass + ":" + directTarget, out carNo);
                    mapping[cClass + ":" + rawName] = new RealPilot { Name = directTarget, CarNo = carNo, Score = 1.0 };
                    usedNames.Add(directTarget);
                    continue;
                }

                int lv;
                if (!GenericLevelMap.TryGetValue(rawName, out lv))
                {
                    // Reserve any already-real or human driver name so we never duplicate it
                    usedNames.Add(rawName);
                    continue;
                }

                if (string.IsNullOrEmpty(cClass)) continue;

                string entryKey = cClass + ":" + rawName;
                if (seenEntries.Add(entryKey))
                {
                    aiEntries.Add(new KeyValuePair<string, string>(cClass, rawName));
                }
            }

            // Sort ALL AI globally by Level (L1 -> L30) and match 1-to-1 to the track-ranked class roster
            aiEntries.Sort((a, b) =>
            {
                int la = GenericLevelMap[a.Value];
                int lb = GenericLevelMap[b.Value];
                int cmp = la.CompareTo(lb);
                if (cmp != 0) return cmp;
                return string.Compare(a.Value, b.Value, StringComparison.OrdinalIgnoreCase);
            });

            for (int i = 0; i < aiEntries.Count; i++)
            {
                string cClass = aiEntries[i].Key;
                string aiName = aiEntries[i].Value;

                List<RealPilot> classRoster = null;
                ClassRosterMap.TryGetValue(cClass, out classRoster);
                classRoster = GetEffectiveRoster("C|" + cClass, classRoster, cClass, trackTokens);

                var picked = PickUnusedPilot(null, classRoster, usedNames);
                if (picked != null)
                {
                    mapping[cClass + ":" + aiName] = picked;
                }
            }
            return mapping;
        }

        private void ApplyMappingToList(List<Opponent> list, Dictionary<string, RealPilot> sessionMap, string fallbackClass, bool updatePosLevels)
        {
            if (list == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                ApplyMappingToOpponent(list[i], sessionMap, fallbackClass, updatePosLevels);
            }
        }

        private void ApplyMappingToOpponent(Opponent opp, Dictionary<string, RealPilot> sessionMap, string fallbackClass, bool updatePosLevels)
        {
            if (opp == null || string.IsNullOrEmpty(opp.Name)) return;
            string rawName = AiSuffixRegex.Replace(opp.Name, "").Trim();
            string cClass = NormalizeClass(!string.IsNullOrEmpty(opp.CarClass) ? opp.CarClass : fallbackClass);
            if (string.IsNullOrEmpty(cClass)) return;

            int lv = 0;
            bool hasLv = GenericLevelMap.TryGetValue(rawName, out lv);
            if (updatePosLevels && opp.Position >= 1 && opp.Position <= 64)
            {
                _posLevels[opp.Position] = hasLv ? ("L" + lv) : "";
            }

            RealPilot pilot;
            if (sessionMap != null && sessionMap.TryGetValue(cClass + ":" + rawName, out pilot) && pilot != null)
            {
                string displayName = (ShowLevelTag && hasLv) ? (pilot.Name + " [L" + lv + "]") : pilot.Name;
                opp.Name = displayName;
                opp.ShortName = displayName;
                opp.Initials = GetInitials(pilot.Name);
                if (!string.IsNullOrEmpty(pilot.CarNo)) opp.CarNumber = pilot.CarNo;
                return;
            }

            string carNo;
            if (CarNoMap.TryGetValue(cClass + ":" + rawName, out carNo) && !string.IsNullOrEmpty(carNo))
            {
                opp.CarNumber = carNo;
            }
        }

        public void DataUpdate(PluginManager pluginManager, ref GameData data)
        {
            EnsureBeforeGarySwallow(pluginManager);
            for (int i = 1; i <= 64; i++) _posLevels[i] = "";
            if (data == null || data.NewData == null) return;
            string fbClass = data.NewData.CarClass;
            var trackTokens = ExtractTrackTokens(data.NewData);
            var sessionMap = BuildDynamicSessionMapping(data.NewData.Opponents, fbClass, trackTokens);
            ApplyMappingToList(data.NewData.Opponents, sessionMap, fbClass, true);
            ApplyMappingToList(data.NewData.OpponentsPlayerClass, sessionMap, fbClass, false);
            ApplyMappingToList(data.NewData.OpponentsAheadOnTrack, sessionMap, fbClass, false);
            ApplyMappingToList(data.NewData.OpponentsBehindOnTrack, sessionMap, fbClass, false);
            ApplyMappingToList(data.NewData.OpponentsAheadOnTrackPlayerClass, sessionMap, fbClass, false);
            ApplyMappingToList(data.NewData.OpponentsBehindOnTrackPlayerClass, sessionMap, fbClass, false);
            ApplyMappingToOpponent(data.NewData.BestLapOpponent, sessionMap, fbClass, false);
            ApplyMappingToOpponent(data.NewData.BestLapSameClassOpponent, sessionMap, fbClass, false);
        }
    }
}