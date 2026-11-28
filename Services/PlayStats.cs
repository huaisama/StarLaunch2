/*=====================================================================
   StarLaunch · 游戏时长统计（主页「本周游戏」）
   ---------------------------------------------------------------------
   以前主页那张柱状图是写死在 index.html 里的假数据（12.6 小时 / +18%）。
   现在真记：每次启动游戏写一条会话，退出时补上时长，按「本周（周一起）」
   聚合成 7 根柱子。

   文件：配置目录里的 playtime.json（和 StarLaunch.config.json 同目录）
     { version: 1, sessions: [ { dir, version, name, start, seconds } ] }
   start 是 Unix 毫秒，seconds 为 0 表示「还在跑」。

   「一次启动」的计数口径（主页那句「共 N 次启动」和 7 根柱子用的是同一个）：
   · 时长必须到 MinSeconds（30 秒）才算数。Java 起来了但游戏没进得去（闪退、
     JVM 参数不认、Java 版本不对、内存不够）几秒就退出的那种一律撤掉记录：
     那是「启动失败」，不是「进入游戏一次」。
   · 游戏跑着的时候 GameLauncher 每分钟调一次 CheckpointSession() 落盘，
     所以关掉启动器（或者启动器被结束掉）也不至于把这一次变成 0 秒然后丢掉。
   · 关掉启动器后游戏还在跑的那条记录会停在最后一次检查点：次数算上、时长偏短。
     48 小时都收不了尾的 0 秒记录直接当垃圾清掉。

   只保留最近 400 条，文件不会无限长。超上限时先清「没时长」的孤儿记录，
   不能让它们把真实游戏记录挤出去（以前按条数一刀切，攒够 400 条就开始丢真数据）。
   =====================================================================*/
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StarLaunch.Services
{
    /// <summary>一次游戏会话。</summary>
    internal sealed class PlaySession
    {
        /// <summary>游戏目录（.minecraft 根）。</summary>
        public string Dir { get; set; } = string.Empty;

        /// <summary>版本目录名（versions 下的一级子目录）。</summary>
        public string Version { get; set; } = string.Empty;

        /// <summary>启动时显示的名字，只给人看。</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>开始时间（Unix 毫秒）。</summary>
        public long Start { get; set; }

        /// <summary>时长（秒）；0 表示还在跑或没记到。</summary>
        public long Seconds { get; set; }

        [JsonIgnore]
        public DateTimeOffset StartedAt => DateTimeOffset.FromUnixTimeMilliseconds(Start);
    }

    internal sealed class PlayStatsFile
    {
        public int Version { get; set; } = 1;
        public List<PlaySession> Sessions { get; set; } = new List<PlaySession>();
    }

    /// <summary>一周的汇总（周一到周日）。</summary>
    internal sealed class PlayWeek
    {
        /// <summary>7 天的秒数，下标 0 = 周一。</summary>
        public long[] Days { get; } = new long[7];

        /// <summary>7 天里每天「进入游戏」的次数，下标 0 = 周一；和 Days 同一口径。</summary>
        public int[] DaySessions { get; } = new int[7];

        public long TotalSeconds { get; set; }

        /// <summary>
        /// 本周「进入游戏」的次数。只算时长到 <see cref="PlayStats.MinSessionSeconds"/> 的会话：
        /// 进程起来 1 秒就闪退的那次是启动失败，不该被数成一次启动。
        /// </summary>
        public int Sessions { get; set; }

        /// <summary>
        /// 上周同一口径的总时长，用来算涨跌。
        /// 注意：这是「整周 7 天」的总量，而本周才过了几天，直接相除会永远得到
        /// 一个巨大的负数（周一时本周 0 小时、上周 10 小时 → -100%）。
        /// 所以比对走下面按「同期」算的 <see cref="ComparedSeconds"/>。
        /// </summary>
        public long LastWeekSeconds { get; set; }

        /// <summary>
        /// 上周「和本周同一段」的时长：本周只过到周四，就只取上周一到周四。
        /// 算得太少的对比没有意义，由前端决定要不要显示。
        /// </summary>
        public long ComparedSeconds { get; set; }

        /// <summary>本次对比覆盖的天数（1 = 只有周一，7 = 整周都过完了）。</summary>
        public int ComparedDays { get; set; }

        /// <summary>
        /// 相对上周同期涨跌的百分比；上周同期为 0 时返回 null（不编造涨幅）。
        /// 四舍五入到整数，但绝不把「-0.4%」显示成「-0%」那种东西。
        /// </summary>
        public double? DeltaPercent
        {
            get
            {
                if (ComparedSeconds <= 0) return null;
                double value = (TotalSeconds - ComparedSeconds) * 100.0 / ComparedSeconds;
                double rounded = Math.Round(value, 0);
                return rounded == 0 ? 0 : rounded;
            }
        }

        public Dictionary<string, object?> ToView()
        {
            return new Dictionary<string, object?>
            {
                ["days"] = Days,
                ["daySessions"] = DaySessions,
                ["totalSeconds"] = TotalSeconds,
                ["sessions"] = Sessions,
                ["minSeconds"] = PlayStats.MinSessionSeconds,
                ["lastWeekSeconds"] = LastWeekSeconds,
                ["comparedSeconds"] = ComparedSeconds,
                ["comparedDays"] = ComparedDays,
                ["deltaPercent"] = DeltaPercent
            };
        }
    }

    internal static class PlayStats
    {
        /// <summary>太短的会话不算「进入游戏」：点了启动就闪退、又或者点错了立刻关掉。</summary>
        private const long MinSeconds = 30;

        /// <summary>「一次启动」的时长门槛（秒），给宿主写日志和网页解释口径用。</summary>
        public static long MinSessionSeconds => MinSeconds;

        /// <summary>保留的会话条数上限。</summary>
        private const int MaxSessions = 400;

        /// <summary>未收尾（0 秒）的会话最多留这么久；超过它还能等到的只剩孤儿记录。</summary>
        private const int MaxOpenHours = 48;

        private static readonly object Gate = new object();
        private static readonly JsonSerializerOptions SerializerOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static string FilePath => Path.Combine(LauncherConfigStore.Folder, "playtime.json");

        /// <summary>
        /// 游戏进程起来了：先落一条 0 秒的记录。
        /// 万一启动器先被关掉，这条记录还在（0 秒不会被算成一次启动）。
        /// 游戏真的跑起来之后由 <see cref="CheckpointSession"/> 把时长补上。
        /// </summary>
        public static void BeginSession(string dir, string versionId, string name, DateTimeOffset startedAt)
        {
            lock (Gate)
            {
                var file = Load();
                file.Sessions.Add(new PlaySession
                {
                    Dir = GameDirs.NormalizePath(dir),
                    Version = versionId ?? string.Empty,
                    Name = name ?? string.Empty,
                    Start = startedAt.ToUnixTimeMilliseconds(),
                    Seconds = 0
                });
                Save(file);
            }
        }

        /// <summary>
        /// 游戏还在跑的时候（GameLauncher 每分钟调一次）把已玩时长落盘。
        /// 这样「启动器关了 / 启动器被结束掉，游戏还在后台跑」不会把这次会话丢成 0 秒：
        /// 记录里已经有时长，下次统计照样算进「共 N 次启动」和柱状图。
        /// </summary>
        public static void CheckpointSession(string dir, string versionId, DateTimeOffset startedAt, TimeSpan elapsed)
        {
            long start = startedAt.ToUnixTimeMilliseconds();
            long seconds = (long)Math.Round(Math.Max(0, elapsed.TotalSeconds));

            lock (Gate)
            {
                var file = Load();
                PlaySession? target = FindSession(file, start, versionId);

                if (target == null)
                {
                    if (seconds < MinSeconds) return;
                    target = new PlaySession
                    {
                        Dir = GameDirs.NormalizePath(dir),
                        Version = versionId ?? string.Empty,
                        Name = versionId ?? string.Empty,
                        Start = start,
                        Seconds = seconds
                    };
                    file.Sessions.Add(target);
                    Save(file);
                    return;
                }

                // 没到门槛先维持现状（退出时由 EndSession 决定这条留不留），
                // 也别回退：检查点是往前走的时间，值只能变大。
                if (seconds < MinSeconds || seconds < target.Seconds) return;

                target.Seconds = seconds;
                Save(file);
            }
        }

        /// <summary>游戏退出了：把这条记录补上真实时长；没到门槛的直接撤掉。</summary>
        public static void EndSession(string dir, string versionId, DateTimeOffset startedAt, TimeSpan duration)
        {
            long start = startedAt.ToUnixTimeMilliseconds();
            long seconds = (long)Math.Round(duration.TotalSeconds);
            if (seconds < 0) seconds = 0;

            lock (Gate)
            {
                var file = Load();
                PlaySession? target = FindSession(file, start, versionId);

                if (target == null)
                {
                    if (seconds < MinSeconds) return;
                    file.Sessions.Add(new PlaySession
                    {
                        Dir = GameDirs.NormalizePath(dir),
                        Version = versionId ?? string.Empty,
                        Name = versionId ?? string.Empty,
                        Start = start,
                        Seconds = seconds
                    });
                }
                else if (seconds < MinSeconds)
                {
                    // BeginSession 在进程起来时就写了这条。秒数不到门槛说明游戏没进去
                    // （闪退 / JVM 参数不认 / 内存不够），直接撤掉 —— 这是启动失败，不是一次进入游戏。
                    file.Sessions.Remove(target);
                }
                else
                {
                    target.Seconds = seconds;
                }

                Save(file);
            }
        }

        /// <summary>按「开始时间 + 版本」找回这一轮的记录（从新往旧找，同一毫秒也分得开）。</summary>
        private static PlaySession? FindSession(PlayStatsFile file, long start, string? versionId)
        {
            for (int index = file.Sessions.Count - 1; index >= 0; index -= 1)
            {
                var item = file.Sessions[index];
                if (item.Start != start) continue;
                if (!string.Equals(item.Version, versionId, StringComparison.OrdinalIgnoreCase)) continue;
                return item;
            }
            return null;
        }

        /// <summary>本周（周一起）每天的时长。</summary>
        public static PlayWeek Week()
        {
            var summary = new PlayWeek();

            DateTimeOffset now = DateTimeOffset.Now;
            DateTime today = now.Date;
            // DayOfWeek 里周日是 0，这里换算成「周一 = 0」
            int offset = ((int)today.DayOfWeek + 6) % 7;
            DateTime monday = today.AddDays(-offset);
            DateTime nextMonday = monday.AddDays(7);
            DateTime lastMonday = monday.AddDays(-7);
            // 「上周同期」的截止点：本周已经过去了多久，上周就只比到同一时刻。
            // 注意用 now.DateTime（本地时钟）减 monday，别用 monday.ToLocalTime()——
            // DateTimeKind.Unspecified 会被当成 UTC 再加一次时区偏移。
            DateTime comparedUntil = lastMonday.Add(now.DateTime - monday);

            // 对比覆盖的天数：周一当天算 1 天，整周过完是 7 天
            summary.ComparedDays = Math.Min(7, offset + 1);

            lock (Gate)
            {
                foreach (var session in Load().Sessions)
                {
                    // 计时门槛就是「有没有真的进到游戏里」：不到门槛的那几条
                    // （Java 起来 1 秒就退出、点错了立刻关掉）不算启动次数，
                    // 也不算时长 —— 否则「共 N 次启动」会越点越多。
                    if (session.Seconds < MinSeconds) continue;

                    DateTime local;
                    try
                    {
                        local = session.StartedAt.ToLocalTime().DateTime;
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        continue;
                    }

                    if (local >= monday && local < nextMonday)
                    {
                        int day = (local.Date - monday).Days;
                        if (day >= 0 && day < 7)
                        {
                            summary.Days[day] += session.Seconds;
                            summary.DaySessions[day] += 1;
                        }
                        summary.TotalSeconds += session.Seconds;
                        summary.Sessions += 1;
                    }
                    else if (local >= lastMonday && local < monday)
                    {
                        summary.LastWeekSeconds += session.Seconds;

                        // 只累计到「本周已经过到的那个时刻」，跟本周是同口径
                        if (local <= comparedUntil) summary.ComparedSeconds += session.Seconds;
                    }
                }
            }

            return summary;
        }

        /// <summary>某个版本最后一次启动的时间（没有记录时返回 null）。</summary>
        public static DateTimeOffset? LastPlayed(string dir, string versionId)
        {
            string folder = GameDirs.NormalizePath(dir);
            DateTimeOffset? newest = null;

            lock (Gate)
            {
                foreach (var session in Load().Sessions)
                {
                    if (!string.Equals(session.Version, versionId, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.Equals(GameDirs.NormalizePath(session.Dir), folder, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (newest == null || session.StartedAt > newest) newest = session.StartedAt;
                }
            }

            return newest;
        }

        /// <summary>
        /// 把我们的记录并进 launcher_profiles 的「上次启动」表：
        /// 官方启动器不一定会更新它，自己记的才是准的。
        /// </summary>
        public static void MergeLastPlayed(string gameDir, IDictionary<string, DateTimeOffset> map)
        {
            if (map == null) return;
            string folder = GameDirs.NormalizePath(gameDir);

            lock (Gate)
            {
                foreach (var session in Load().Sessions)
                {
                    if (!string.Equals(GameDirs.NormalizePath(session.Dir), folder, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var when = session.StartedAt;
                    if (map.TryGetValue(session.Version, out var known) && known >= when) continue;
                    map[session.Version] = when;
                }
            }
        }

        /* -----------------------------------------------------------------
           读写
           ----------------------------------------------------------------- */

        private static PlayStatsFile Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return new PlayStatsFile();
                var file = JsonSerializer.Deserialize<PlayStatsFile>(
                    File.ReadAllText(FilePath), SerializerOptions);
                if (file == null) return new PlayStatsFile();
                if (file.Sessions == null) file.Sessions = new List<PlaySession>();
                PruneOpen(file);
                return file;
            }
            catch (Exception)
            {
                // 文件坏了就当没有：统计丢了不影响玩游戏
                return new PlayStatsFile();
            }
        }

        /// <summary>
        /// 清掉「永远等不到收尾」的 0 秒会话：启动器被结束掉、游戏还在后台跑着时，
        /// BeginSession 写的那条记录再也没人去补时长。留 48 小时是给「游戏一直挂着」
        /// 的余量，再久的多半是崩溃留下的垃圾。有检查点的记录（Seconds &gt; 0）不会被清。
        /// </summary>
        private static void PruneOpen(PlayStatsFile file)
        {
            long cutOff = DateTimeOffset.Now.AddHours(-MaxOpenHours).ToUnixTimeMilliseconds();
            file.Sessions.RemoveAll(item => item.Seconds <= 0 && item.Start < cutOff);
        }

        /// <summary>
        /// 超过上限时先删「没时长」的孤儿记录（它们对统计没有任何贡献），
        /// 再删最旧的已结束会话；最后一条可能是正在跑的游戏，永远留着。
        /// 以前按条数一刀切，0 秒记录攒到 400 条后真实的游戏记录就开始被挤掉。
        /// </summary>
        private static void Trim(PlayStatsFile file)
        {
            int excess = file.Sessions.Count - MaxSessions;
            if (excess <= 0) return;

            for (int index = 0; index < file.Sessions.Count - 1 && excess > 0; )
            {
                if (file.Sessions[index].Seconds > 0)
                {
                    index += 1;
                    continue;
                }
                file.Sessions.RemoveAt(index);
                excess -= 1;
            }

            if (excess <= 0) return;
            int removable = Math.Min(excess, file.Sessions.Count - 1);
            if (removable > 0) file.Sessions.RemoveRange(0, removable);
        }

        private static void Save(PlayStatsFile file)
        {
            try
            {
                Trim(file);

                string folder = Path.GetDirectoryName(FilePath) ?? LauncherConfigStore.Folder;
                Directory.CreateDirectory(folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(file, SerializerOptions));
            }
            catch (Exception)
            {
                // 写不进去就算了，统计不是关键路径
            }
        }

        /// <summary>把秒数写成「3.2 小时 / 12 分钟」这种给人看的串。</summary>
        public static string FormatDuration(long seconds)
        {
            if (seconds <= 0) return "0 秒";
            if (seconds < 60) return seconds + " 秒";
            if (seconds >= 3600)
            {
                return (seconds / 3600.0).ToString("0.0", CultureInfo.InvariantCulture) + " 小时";
            }
            return Math.Max(1, seconds / 60) + " 分钟";
        }
    }
}
