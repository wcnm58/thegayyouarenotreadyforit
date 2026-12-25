using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 存档文件外壳：版本号 + 写入时间 + 进度数据。
    /// 文件位于 persistentDataPath/Save/ 下，纯 JSON，便于后续接入 Steam Cloud 等云存档同步。
    /// </summary>
    [Serializable]
    public class SaveEnvelope
    {
        public int version;         // 存档格式版本号（见 SaveSystem.CurrentVersion）
        public string savedAtUtc;   // 写入时间（ISO 8601 UTC，排查问题 / 云存档冲突用）
        public MetaProgress data;   // 实际进度
    }

    /// <summary>最近一次读档的数据来源（HUD 提示 / 测试用）。</summary>
    public enum SaveLoadSource
    {
        None = 0,     // 尚未读档
        Main = 1,     // 正式存档 save.json
        Backup = 2,   // 正式存档损坏 / 缺失，自动读取了 save_backup.json
        Legacy = 3,   // 从旧版 PlayerPrefs 存档迁移而来
        New = 4       // 没有可用存档，返回全新进度
    }

    /// <summary>
    /// 文件型存档系统（替代 PlayerPrefs）：
    /// - 目录：persistentDataPath/Save/，包含 save.json（正式）、save_backup.json（上一份备份）、save_temp.json（写入临时文件）
    /// - 保存：写 save_temp.json → 回读校验（解析 + 版本 + 字段合法性）→ 原子替换正式存档并把旧正式存档轮换成备份
    /// - 读取：正式存档损坏时自动读取备份并用备份恢复正式存档；损坏文件保留为 save_corrupt.json 便于人工恢复
    /// - 版本号：文件内带 version；旧版本（无版本号的原始 MetaProgress JSON / 旧 PlayerPrefs 存档）自动迁移
    /// - 非法字段：读档时逐项检查并由 MetaProgress.Normalize 修复（负资源、越界等级、未知符石、超槽位镶嵌等）
    /// - 删除：仅由玩家在界面上二次确认后调用 Delete()，会同时清除正式 / 备份 / 临时 / 损坏文件
    /// </summary>
    public static class SaveSystem
    {
        /// <summary>当前存档格式版本号。结构变化时 +1，并在 Migrate 中补充逐级迁移。</summary>
        public const int CurrentVersion = 2;

        public const string SaveFolderName = "Save";
        public const string SaveFileName = "save.json";
        public const string BackupFileName = "save_backup.json";
        public const string TempFileName = "save_temp.json";
        public const string CorruptFileName = "save_corrupt.json";
        public const string BackupCorruptFileName = "save_backup_corrupt.json";

        /// <summary>旧版 PlayerPrefs 存档键（仅用于一次性迁移读取）。</summary>
        public const string SaveKey = "yhlh_save_v1";

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        /// <summary>测试用：非空时存档读写都指向该目录，避免动到玩家真实存档。</summary>
        public static string DirectoryOverride { get; set; }

        public static string SaveDirectory
        {
            get
            {
                if (!string.IsNullOrEmpty(DirectoryOverride)) return DirectoryOverride;
                return Path.Combine(Application.persistentDataPath, SaveFolderName);
            }
        }

        public static string SavePath { get { return Path.Combine(SaveDirectory, SaveFileName); } }
        public static string BackupPath { get { return Path.Combine(SaveDirectory, BackupFileName); } }
        public static string TempPath { get { return Path.Combine(SaveDirectory, TempFileName); } }
        public static string CorruptPath { get { return Path.Combine(SaveDirectory, CorruptFileName); } }
        public static string BackupCorruptPath { get { return Path.Combine(SaveDirectory, BackupCorruptFileName); } }

        // ---- 最近一次读档 / 写档的诊断信息 ----
        public static SaveLoadSource LastLoadSource { get; private set; } = SaveLoadSource.None;
        /// <summary>面向玩家的提示（空字符串 = 正常读档）。例如「检测到存档损坏，已自动从备份恢复进度。」</summary>
        public static string LastLoadNotice { get; private set; } = "";
        /// <summary>最近一次读档时检查并修复的非法字段数量（0 = 数据合法）。</summary>
        public static int LastRepairCount { get; private set; }
        /// <summary>最近一次 Save 是否成功（写入 + 校验 + 替换全部完成）。</summary>
        public static bool LastSaveSucceeded { get; private set; }

        // ---- 延迟批量保存（v4.7）----
        /// <summary>标脏后延迟多久落盘（秒，不受暂停 timeScale 影响）。</summary>
        public const float DeferredSaveDelay = 2f;
        /// <summary>当前是否有尚未落盘的脏数据（拾取资源等高频操作只标脏，不立即写盘）。</summary>
        public static bool HasPendingSave { get; private set; }
        /// <summary>实际执行 Save 写入的次数（诊断 / 测试用：验证拾取不会每次都写盘）。</summary>
        public static int SaveWriteCount { get; private set; }
        private static MetaProgress _pendingMeta;
        private static float _pendingSince;

        /// <summary>
        /// 标记进度已变化，稍后由 Tick 批量落盘（默认 2 秒）。
        /// 用于拾取强化石 / 碎片 / 符石这类高频操作；购买升级、装备更换、关卡结算、返回主菜单等关键节点请直接调用 Flush。
        /// </summary>
        public static void MarkDirty(MetaProgress meta)
        {
            if (meta == null) return;
            if (!HasPendingSave)
            {
                _pendingMeta = meta;
                _pendingSince = Time.unscaledTime;
                HasPendingSave = true;
            }
        }

        /// <summary>每帧调用（GameManager.Update）：标脏后超过 DeferredSaveDelay 秒则批量落盘。</summary>
        public static void Tick(float unscaledNow)
        {
            if (!HasPendingSave) return;
            if (unscaledNow - _pendingSince >= DeferredSaveDelay) FlushPending();
        }

        /// <summary>若有脏数据则立即落盘（返回 true 表示本次写了盘）。</summary>
        public static bool FlushPending()
        {
            if (!HasPendingSave) return false;
            MetaProgress meta = _pendingMeta;
            HasPendingSave = false;
            _pendingMeta = null;
            if (meta == null) return false;
            Save(meta);
            return true;
        }

        /// <summary>立即保存并清掉待写标记（购买升级 / 装备更换 / 关卡结算 / 返回主菜单 / 退出时调用）。</summary>
        public static bool Flush(MetaProgress meta)
        {
            if (meta == null) return false;
            HasPendingSave = false;
            _pendingMeta = null;
            return Save(meta);
        }

        /// <summary>丢弃待写标记（重置存档 / 读档时调用，不影响已写文件）。</summary>
        public static void ClearPending()
        {
            HasPendingSave = false;
            _pendingMeta = null;
        }

        /// <summary>测试用：清零写入次数统计。</summary>
        public static void ResetWriteStats()
        {
            SaveWriteCount = 0;
            ClearPending();
        }

        // ------------------------------------------------------------------
        // 读档
        // ------------------------------------------------------------------
        public static MetaProgress Load()
        {
            ClearPending();
            LastLoadSource = SaveLoadSource.New;
            LastLoadNotice = "";
            LastRepairCount = 0;

            bool mainExisted = File.Exists(SavePath);
            bool hadCorrupt = false;

            // 1) 正式存档
            if (mainExisted)
            {
                MetaProgress main;
                string err;
                if (TryReadSaveFile(SavePath, out main, out err))
                {
                    LastLoadSource = SaveLoadSource.Main;
                    return main;
                }
                hadCorrupt = true;
                Debug.LogWarning("[SaveSystem] 正式存档损坏（" + err + "），尝试读取备份：" + SavePath);
                QuarantineCorrupt(SavePath, CorruptPath);
            }

            // 2) 备份存档：读取成功后顺手把正式存档恢复成备份内容，下次启动直接走正式存档
            if (File.Exists(BackupPath))
            {
                MetaProgress backup;
                string err;
                if (TryReadSaveFile(BackupPath, out backup, out err))
                {
                    bool restored = TryRestoreFromBackup();
                    LastLoadSource = SaveLoadSource.Backup;
                    LastLoadNotice = hadCorrupt
                        ? "检测到存档损坏，已自动从备份恢复进度。"
                        : "未找到正式存档，已从备份恢复进度。";
                    if (!restored) LastLoadNotice += "（备份文件暂时无法写回，当前进度来自备份）";
                    Debug.LogWarning("[SaveSystem] " + LastLoadNotice);
                    return backup;
                }
                Debug.LogWarning("[SaveSystem] 备份存档同样损坏（" + err + "），已保留为 " + BackupCorruptFileName);
                QuarantineCorrupt(BackupPath, BackupCorruptPath);
                hadCorrupt = true;
            }

            // 3) 旧版 PlayerPrefs 存档：一次性迁移到文件存档
            bool hasLegacy;
            MetaProgress legacy = TryLoadLegacyPrefs(out hasLegacy);
            if (legacy != null)
            {
                // 迁移 = 写入新格式文件；写入成功后才删掉旧的 PlayerPrefs 键
                if (Save(legacy))
                {
                    try
                    {
                        PlayerPrefs.DeleteKey(SaveKey);
                        PlayerPrefs.Save();
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning("[SaveSystem] 清理旧版存档键失败：" + e.Message);
                    }
                }
                LastLoadSource = SaveLoadSource.Legacy;
                LastLoadNotice = "已将旧版存档迁移为新的文件存档。";
                return legacy;
            }
            if (hasLegacy) Debug.LogWarning("[SaveSystem] 旧版 PlayerPrefs 存档无法解析，已跳过迁移（原数据保留）。");

            // 4) 没有可用存档：返回全新进度（不自动写盘，等玩家有实际操作时再保存）
            LastLoadSource = SaveLoadSource.New;
            if (hadCorrupt)
            {
                LastLoadNotice = "存档与备份均已损坏，损坏文件已保留（" + CorruptFileName + "），当前为全新进度。";
                Debug.LogWarning("[SaveSystem] " + LastLoadNotice);
            }
            return new MetaProgress();
        }

        // ------------------------------------------------------------------
        // 写档
        // ------------------------------------------------------------------
        /// <summary>
        /// 保存进度：写临时文件 → 回读校验 → 替换正式存档并把旧正式存档轮换成备份。
        /// 返回 true 表示整条流程成功；任何一步失败都不会破坏已有的正式存档与备份。
        /// </summary>
        public static bool Save(MetaProgress meta)
        {
            LastSaveSucceeded = false;
            SaveWriteCount++;
            if (meta == null) return false;
            try
            {
                string dir = SaveDirectory;
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                SaveEnvelope env = new SaveEnvelope
                {
                    version = CurrentVersion,
                    savedAtUtc = DateTime.UtcNow.ToString("o"),
                    data = meta
                };
                string json = JsonUtility.ToJson(env, true);

                // 1) 写入临时文件（UTF-8 无 BOM）
                File.WriteAllText(TempPath, json, Utf8NoBom);

                // 2) 回读校验：能解析、版本匹配、字段完整且合法
                MetaProgress verified;
                string err;
                if (!TryReadSaveFile(TempPath, out verified, out err))
                {
                    Debug.LogError("[SaveSystem] 临时存档校验失败，已放弃本次写入（正式存档与备份保持不变）：" + err);
                    TryDeleteFile(TempPath);
                    return false;
                }

                // 3) 轮换 + 4) 替换正式存档，旧正式存档保留为备份
                RotateTempIntoSave();
                LastSaveSucceeded = true;
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError("[SaveSystem] 写入存档失败：" + e.Message);
                TryDeleteFile(TempPath);
                return false;
            }
        }

        /// <summary>把已校验的临时文件转正：旧正式存档 → save_backup.json，临时文件 → save.json。</summary>
        private static void RotateTempIntoSave()
        {
            bool mainValid = false;
            if (File.Exists(SavePath))
            {
                MetaProgress oldCheck;
                mainValid = TryReadSaveFileQuiet(SavePath, out oldCheck);
                if (!mainValid)
                {
                    // 现有正式存档已损坏：隔离保留，绝不把损坏文件轮换成备份（否则会覆盖掉唯一的好备份）
                    QuarantineCorrupt(SavePath, CorruptPath);
                }
            }

            if (mainValid)
            {
                try
                {
                    if (File.Exists(BackupPath)) File.Delete(BackupPath);
                    File.Replace(TempPath, SavePath, BackupPath);   // 原子替换：旧正式存档直接成为备份
                    return;
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[SaveSystem] File.Replace 不可用，回退为手动轮换：" + e.Message);
                    if (File.Exists(BackupPath)) File.Delete(BackupPath);
                    File.Move(SavePath, BackupPath);
                    File.Move(TempPath, SavePath);
                    return;
                }
            }

            // 没有旧的合法正式存档：只把临时文件转正，已有备份保持不变
            if (File.Exists(SavePath)) File.Delete(SavePath);
            File.Move(TempPath, SavePath);
        }

        /// <summary>用备份恢复正式存档（读备份成功时调用）。</summary>
        private static bool TryRestoreFromBackup()
        {
            try
            {
                string dir = SaveDirectory;
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string backupJson = File.ReadAllText(BackupPath, Utf8NoBom);
                // 先写临时文件再替换，避免恢复过程中再次中断留下半截正式存档
                File.WriteAllText(TempPath, backupJson, Utf8NoBom);
                MetaProgress check;
                if (!TryReadSaveFileQuiet(TempPath, out check))
                {
                    TryDeleteFile(TempPath);
                    return false;
                }
                if (File.Exists(SavePath)) File.Delete(SavePath);
                File.Move(TempPath, SavePath);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SaveSystem] 从备份恢复正式存档失败：" + e.Message);
                TryDeleteFile(TempPath);
                return false;
            }
        }

        // ------------------------------------------------------------------
        // 删除（玩家主动重置存档，界面上需二次确认）
        // ------------------------------------------------------------------
        public static void Delete()
        {
            ClearPending();
            TryDeleteFile(SavePath);
            TryDeleteFile(BackupPath);
            TryDeleteFile(TempPath);
            TryDeleteFile(CorruptPath);
            TryDeleteFile(BackupCorruptPath);
            try
            {
                // 旧版 PlayerPrefs 键一并清掉，避免重置后又被迁移逻辑读回来
                if (PlayerPrefs.HasKey(SaveKey))
                {
                    PlayerPrefs.DeleteKey(SaveKey);
                    PlayerPrefs.Save();
                }
            }
            catch (Exception)
            {
                // 忽略
            }
        }

        // ------------------------------------------------------------------
        // 解析 / 校验 / 迁移
        // ------------------------------------------------------------------
        /// <summary>
        /// 读取并校验一个存档文件。成功时返回 true 并通过 meta 输出修复后的进度，同时更新 LastRepairCount。
        /// 同时兼容：带版本号的新格式信封、无版本号的旧格式原始 MetaProgress JSON。
        /// </summary>
        public static bool TryReadSaveFile(string path, out MetaProgress meta, out string error)
        {
            meta = null;
            error = "";
            int repairs = 0;
            try
            {
                if (!File.Exists(path)) { error = "文件不存在"; return false; }
                string json = File.ReadAllText(path, Utf8NoBom);
                if (!TryParseSaveJson(json, out meta, out repairs, out error)) return false;
                LastRepairCount = repairs;
                if (repairs > 0) Debug.LogWarning("[SaveSystem] 存档中有 " + repairs + " 处非法字段已自动修复：" + path);
                return true;
            }
            catch (Exception e)
            {
                error = e.Message;
                return false;
            }
        }

        /// <summary>内部校验用：读取并校验存档文件，但不改动对外的读档诊断信息（LastRepairCount 等）。</summary>
        private static bool TryReadSaveFileQuiet(string path, out MetaProgress meta)
        {
            meta = null;
            try
            {
                if (!File.Exists(path)) return false;
                string json = File.ReadAllText(path, Utf8NoBom);
                int repairs;
                string err;
                return TryParseSaveJson(json, out meta, out repairs, out err);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// 解析并校验存档 JSON 文本：
        /// - 新格式：{ "version": n, "savedAtUtc": "...", "data": { ... } }
        /// - 旧格式：无版本号的原始 MetaProgress JSON（旧版本存档 / 手动拷贝的旧文件），按 v0 迁移
        /// 版本非法 / 高于当前支持版本 / 结构缺失 → 视为损坏；字段越界 → 由 Normalize 修复并计入 repairs。
        /// </summary>
        private static bool TryParseSaveJson(string json, out MetaProgress meta, out int repairs, out string error)
        {
            meta = null;
            repairs = 0;
            error = "";
            if (string.IsNullOrWhiteSpace(json)) { error = "文件为空"; return false; }

            if (json.IndexOf("\"version\"", StringComparison.Ordinal) >= 0)
            {
                SaveEnvelope env;
                try { env = JsonUtility.FromJson<SaveEnvelope>(json); }
                catch (Exception e) { error = "JSON 解析失败：" + e.Message; return false; }
                if (env == null) { error = "存档结构为空"; return false; }
                if (env.version <= 0) { error = "存档版本号非法：" + env.version; return false; }
                if (env.version > CurrentVersion) { error = "存档版本 " + env.version + " 高于当前支持的版本 " + CurrentVersion; return false; }
                if (env.data == null) { error = "缺少进度数据（data）"; return false; }

                MetaProgress data = env.data;
                if (env.version < CurrentVersion) data = Migrate(env.version, data);
                repairs = data.Normalize();
                meta = data;
                return true;
            }

            // 旧格式：没有版本号的原始 MetaProgress JSON
            if (!LooksLikeLegacyMeta(json)) { error = "不是可识别的存档格式"; return false; }
            MetaProgress raw;
            try { raw = JsonUtility.FromJson<MetaProgress>(json); }
            catch (Exception e) { error = "JSON 解析失败：" + e.Message; return false; }
            if (raw == null) { error = "存档结构为空"; return false; }
            raw = Migrate(0, raw);
            repairs = raw.Normalize();
            meta = raw;
            return true;
        }

        /// <summary>
        /// 旧版本存档迁移：把 fromVersion 的数据升级到 CurrentVersion 的结构。
        /// - v0 → v1：旧版是直接序列化的 MetaProgress（无版本号，来自 PlayerPrefs 或旧文件）。
        ///   新增字段（每把武器 / 法术的解锁与等级、天赋、困难模式、挑战记录等）由 Normalize 补齐默认值并夹取。
        /// - v1 → v2：符石槽位的解锁方式从「每通关一章首领关 +1 槽」改为天赋「符石槽位」（每级 4 点，+1 槽，满级 3 级）。
        ///   旧存档已按首领关开出的槽位折算成对应天赋等级（0..3），避免已有玩家丢失槽位；首领关通关记录本身保留。
        /// - 以后结构变化时：在此按版本逐级迁移（v2 → v3 → ...），不要改动旧分支的含义。
        /// </summary>
        private static MetaProgress Migrate(int fromVersion, MetaProgress data)
        {
            if (data == null) return null;
            if (fromVersion < 2)
            {
                int opened = 0;
                for (int ch = 0; ch < LevelDatabase.ChapterCount; ch++)
                {
                    int bossIndex = LevelDatabase.IndexOf(ch, LevelDatabase.StagesPerChapter - 1);
                    if (data.cleared != null && bossIndex >= 0 && bossIndex < data.cleared.Length && data.cleared[bossIndex]) opened++;
                }
                data.talentRuneSlot = Math.Min(MetaProgress.TalentRuneSlotMax, Math.Max(data.talentRuneSlot, opened));
            }
            return data;
        }

        /// <summary>无版本号文件的最小识别条件：至少包含一个 MetaProgress 的已知字段，避免把 "{}" 之类的空对象当成存档。</summary>
        private static bool LooksLikeLegacyMeta(string json)
        {
            return json.IndexOf("\"materials\"", StringComparison.Ordinal) >= 0
                || json.IndexOf("\"cleared\"", StringComparison.Ordinal) >= 0
                || json.IndexOf("\"weaponUnlocked\"", StringComparison.Ordinal) >= 0
                || json.IndexOf("\"stones\"", StringComparison.Ordinal) >= 0;
        }

        private static MetaProgress TryLoadLegacyPrefs(out bool hasLegacy)
        {
            hasLegacy = false;
            try
            {
                if (!PlayerPrefs.HasKey(SaveKey)) return null;
                hasLegacy = true;
                string json = PlayerPrefs.GetString(SaveKey, "");
                if (string.IsNullOrWhiteSpace(json) || !LooksLikeLegacyMeta(json)) return null;
                MetaProgress m = JsonUtility.FromJson<MetaProgress>(json);
                if (m == null) return null;
                return Migrate(0, m);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SaveSystem] 读取旧版 PlayerPrefs 存档失败：" + e.Message);
                return null;
            }
        }

        // ------------------------------------------------------------------
        // 工具
        // ------------------------------------------------------------------
        /// <summary>把损坏的存档移到隔离文件（保留现场供人工恢复），原路径不再存在。</summary>
        private static void QuarantineCorrupt(string fromPath, string toPath)
        {
            try
            {
                if (!File.Exists(fromPath)) return;
                if (File.Exists(toPath)) File.Delete(toPath);
                File.Move(fromPath, toPath);
                Debug.LogWarning("[SaveSystem] 已保留损坏存档：" + toPath);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SaveSystem] 保留损坏存档失败：" + e.Message);
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception)
            {
                // 忽略
            }
        }
    }
}
