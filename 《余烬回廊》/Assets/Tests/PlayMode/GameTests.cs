using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace EmberCorridor.Tests
{
    /// <summary>
    /// PlayMode 自动化测试：在真实的 Unity 运行时（物理、协程、渲染循环）里验证核心规则。
    /// 覆盖：局外成长数据、武器装填状态机、营地↔关卡↔结算流程、三关通关条件、
    /// 弹道穿平台 / 打高台 / 盾兵减伤、玩家腾空时怪物继续追击、四个法术的基础效果。
    /// 用命令行运行：
    ///   Unity.exe -batchmode -projectPath ... -runTests -testPlatform PlayMode -testResults results.xml
    /// </summary>
    public class GameTests
    {
        private GameObject _root;
        private GameManager _gm;
        private string _testSaveDir;
        private bool _hadLegacySave;
        private string _savedLegacySave;

        [SetUp]
        public void SetUp()
        {
            Time.timeScale = 1f;
            ThrowSolver.AimMode = ThrowAimMode.ThroughCursor;
            // 存档测试隔离：读写指向临时目录，不碰玩家真实存档（Save/ 下三个文件）
            _testSaveDir = Path.Combine(Application.temporaryCachePath, "EmberSaveTests_" + System.Guid.NewGuid().ToString("N"));
            SaveSystem.DirectoryOverride = _testSaveDir;
            _hadLegacySave = PlayerPrefs.HasKey(SaveSystem.SaveKey);
            _savedLegacySave = _hadLegacySave ? PlayerPrefs.GetString(SaveSystem.SaveKey, "") : null;
            SaveSystem.ResetWriteStats();
        }

        [TearDown]
        public void TearDown()
        {
            Time.timeScale = 1f;
            if (_gm != null) _gm.EnterHub();
            if (_root != null) Object.DestroyImmediate(_root);
            _root = null;
            _gm = null;
            FloatingText.Clear();
            Enemy.DestroyAll();
            BreakablePlatform.ClearAll();
            DropRock.ClearAll();
            Iceberg.ClearAll();
            RockWall.ClearAll();
            PoisonCloud.ClearAll();

            // 还原存档环境：取消目录覆盖、删掉测试临时存档目录、还原旧版 PlayerPrefs 键
            SaveSystem.ClearPending();
            SaveSystem.DirectoryOverride = null;
            try { if (Directory.Exists(_testSaveDir)) Directory.Delete(_testSaveDir, true); } catch { }
            if (_hadLegacySave) PlayerPrefs.SetString(SaveSystem.SaveKey, _savedLegacySave);
            else PlayerPrefs.DeleteKey(SaveSystem.SaveKey);
            PlayerPrefs.Save();
        }

        private IEnumerator Boot()
        {
            _root = new GameObject("TestRoot");

            GameObject camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(_root.transform, false);
            Camera cam = camGo.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = 6.2f;
            camGo.AddComponent<CameraFollow>();

            _gm = _root.AddComponent<GameManager>();
            yield return null;          // 等 Start → EnterHub 执行
            _gm.ResetSave();            // 每个测试从干净存档开始
            // 玩法测试默认解锁全部武器与法术（初始只解锁 弓箭/火枪 与 火球/寒霜；解锁与升级规则在纯逻辑测试里单独验证）
            for (int i = 0; i < MetaProgress.WeaponCount; i++) { _gm.Meta.weaponUnlocked[i] = true; _gm.Meta.weaponLevels[i] = 1; }
            for (int i = 0; i < MetaProgress.SpellCount; i++) { _gm.Meta.spellUnlocked[i] = true; _gm.Meta.spellLevels[i] = 1; }
            _gm.Meta.Normalize();
            yield return null;
        }

        /// <summary>开始一个关卡并清空预置敌人，方便单独测试某个机制。</summary>
        private IEnumerator StartCleanLevel(int index)
        {
            for (int i = 0; i < index; i++) _gm.Meta.MarkCleared(i);
            _gm.StartLevel(index);
            yield return null;
            _gm.Level.CancelPendingSpawns();   // 推进关随进度出怪：清场测试里取消待生成的敌人，避免后面移动玩家时干扰
            Enemy.DestroyAll();
            yield return null;          // 等 Destroy 在帧末生效
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            FieldInfo f = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(f, "找不到私有字段 " + fieldName);
            f.SetValue(target, value);
        }

        private static void MovePlayerAway(float x)
        {
            PlayerController p = PlayerController.Instance;
            if (p == null) return;
            p.transform.position = new Vector3(x, 0.63f, 0f);
            Rigidbody2D rb = p.GetComponent<Rigidbody2D>();
            if (rb != null) rb.SetVelocity(Vector2.zero);
        }

        // ==================================================================
        // 1. 纯逻辑：局外成长
        // ==================================================================
        [Test]
        public void MetaProgress_Upgrade_Stones_Equip_Salvage_Unlock()
        {
            // 武器 / 法术：初始只解锁 弓箭 / 火枪 与 火球 / 寒霜，其余需用碎片 + 强化石解锁
            MetaProgress m = new MetaProgress();
            Assert.IsTrue(m.IsWeaponUnlocked(0) && m.IsWeaponUnlocked(1), "初始解锁弓箭与火枪");
            Assert.IsFalse(m.IsWeaponUnlocked(2), "火炮初始未解锁");
            Assert.IsFalse(m.IsSpellUnlocked(2), "磐岩初始未解锁");
            Assert.AreEqual(1, m.WeaponLevel(0), "已解锁武器初始 Lv1");
            Assert.AreEqual(1f, m.WeaponDamageMultiplier(0), 0.0005f, "Lv1 伤害倍率 1.00");
            Assert.IsFalse(m.CanUnlockWeapon(2), "碎片 / 强化石不足不能解锁");
            Assert.IsFalse(m.TryUnlockWeapon(2));

            // 解锁火炮：8 武器碎片 + 20 强化石
            m.weaponShards = MetaProgress.UnlockShardCost;
            m.materials = MetaProgress.UnlockMaterialCost;
            Assert.IsTrue(m.TryUnlockWeapon(2));
            Assert.IsTrue(m.IsWeaponUnlocked(2));
            Assert.AreEqual(1, m.WeaponLevel(2));
            Assert.AreEqual(0, m.weaponShards);
            Assert.AreEqual(0, m.materials);
            Assert.IsFalse(m.TryUnlockWeapon(2), "已解锁的武器不能重复解锁");

            // 升级火炮：只影响火炮自己的等级与伤害倍率，不影响其它武器
            m.weaponShards = 100000;
            m.materials = 100000;
            Assert.IsTrue(m.TryUpgradeWeapon(2));
            Assert.AreEqual(2, m.WeaponLevel(2));
            Assert.AreEqual(1.06f, m.WeaponDamageMultiplier(2), 0.0005f, "该武器每级 +6%");
            Assert.AreEqual(1f, m.WeaponDamageMultiplier(0), 0.0005f, "其它武器不受影响");
            int guard = 0;
            while (m.TryUpgradeWeapon(2) && guard++ < 100) { }
            Assert.AreEqual(MetaProgress.MaxWeaponLv, m.WeaponLevel(2));
            Assert.IsTrue(m.IsWeaponMaxed(2), "满级 Lv10 解锁该武器满级被动");
            Assert.IsFalse(m.CanUpgradeWeapon(2), "满级后不应继续升级");
            Assert.AreEqual(1.54f, m.WeaponDamageMultiplier(2), 0.0005f, "满级 +54%");

            // 法术同样独立解锁与升级（用 法术碎片 + 强化石）
            m.spellShards = MetaProgress.UnlockShardCost;
            m.materials = MetaProgress.UnlockMaterialCost;
            Assert.IsTrue(m.TryUnlockSpell(2), "解锁磐岩：8 法术碎片 + 20 强化石");
            Assert.AreEqual(1, m.SpellLevel(2));
            Assert.AreEqual(0, m.spellShards);
            m.spellShards = 100000;
            m.materials = 100000;
            Assert.IsTrue(m.TryUpgradeSpell(2));
            Assert.AreEqual(1.06f, m.SpellDamageMultiplier(2), 0.0005f, "法术每级 +6%");
            Assert.AreEqual(1f, m.SpellDamageMultiplier(0), 0.0005f, "其它法术不受影响");

            // ---- 符石：槽位 / 镶嵌 / 套装只认紫 + / 分解 ----
            MetaProgress m2 = new MetaProgress();
            Assert.AreEqual(3, m2.UnlockedSlotCount, "开局 3 个符石槽");
            Assert.IsTrue(m2.AddStone(new RuneStone("zhuohen", (int)RuneRarity.White)));
            Assert.IsTrue(m2.AddStone(new RuneStone("zhuohen", (int)RuneRarity.Purple)));
            Assert.IsTrue(m2.AddStone(new RuneStone("lianji", (int)RuneRarity.Purple)));
            Assert.IsTrue(m2.AddStone(new RuneStone("jiji", (int)RuneRarity.Blue)));
            Assert.IsTrue(m2.EquipStone(0));
            Assert.IsTrue(m2.EquipStone(1));
            Assert.IsTrue(m2.EquipStone(2));
            Assert.IsFalse(m2.EquipStone(3), "3 个槽位满了之后不能再镶嵌");
            Assert.AreEqual(3, m2.EquippedCount);

            // 白 + 2 紫攻击类：白不计件，紫灼痕 + 紫连击合计 2 件 → 触发攻击 2 件套；词条线性相加
            RuneLoadout lo = m2.BuildLoadout(1);
            Assert.AreEqual(2, lo.Count(RuneCategory.Attack), "2 颗紫攻击符石（灼痕 + 连击）按大类计 2 件，白不计件");
            Assert.IsTrue(lo.Set2(RuneCategory.Attack), "同类紫+ 2 件即触发攻击 2 件套（无需同种）");
            Assert.IsFalse(lo.Set4(RuneCategory.Attack));
            Assert.AreEqual((6.0f + 9.6f * 0.7f) / 100f + 0.08f, lo.DamageBonus, 0.0005f, "白 6.0% + 紫灼痕 9.6% × 0.7（重复同种增伤递减）+ 攻击 2 件 8%");
            Assert.AreEqual(0.192f, lo.ExtraHitChance, 0.0005f, "紫连击 12% × 1.60 = 19.2%（2 件套为攻击套，不再叠加连击专属 2 件）");
            Assert.AreEqual(19.18f, RuneDatabase.ValueOf(RuneDatabase.DefOf("jiji"), (int)RuneRarity.Blue), 0.05f, "蓝急救 14 × 1.37 = 19.18");

            // 天赋「符石槽位」升 1 级（4 天赋点）→ 第 4 槽；再镶一颗紫灼痕 → 攻击类紫 + 3 件（仍只触发 2 件套）
            m2.talentPoints = 4;
            Assert.IsTrue(m2.TryUpgradeTalent(TalentId.RuneSlot), "天赋「符石槽位」1 级花 4 天赋点");
            Assert.AreEqual(0, m2.talentPoints);
            Assert.AreEqual(4, m2.UnlockedSlotCount);
            Assert.IsTrue(m2.AddStone(new RuneStone("zhuohen", (int)RuneRarity.Purple)));
            Assert.IsTrue(m2.EquipStone(4));
            lo = m2.BuildLoadout(1);
            Assert.AreEqual(3, lo.Count(RuneCategory.Attack), "3 颗紫攻击类（2 灼痕 + 1 连击）");
            Assert.IsTrue(lo.Set2(RuneCategory.Attack));
            Assert.IsFalse(lo.Set4(RuneCategory.Attack));
            Assert.AreEqual((6.0f + 9.6f * 0.7f + 9.6f * 0.49f) / 100f + 0.08f, lo.DamageBonus, 0.0005f, "白 6.0% + 2 紫灼痕（100% / 70% / 49% 递减）+ 攻击 2 件 8%");

            // 分解：只分解未镶嵌的白 / 绿 / 蓝；紫 + 不动
            m2.AddStone(new RuneStone("jiqu", (int)RuneRarity.White));
            m2.AddStone(new RuneStone("jiqu", (int)RuneRarity.Green));
            m2.AddStone(new RuneStone("jiqu", (int)RuneRarity.Purple));
            int gained = m2.SalvageBasicStones();
            Assert.AreEqual(2 + 4 + 8, gained, "只分解未镶嵌的白（2）/ 绿（4）/ 蓝（8）；已镶嵌的与未镶嵌的紫 + 不动");
            Assert.AreEqual(14, m2.materials);
            Assert.AreEqual(5, m2.stones.Count, "已镶嵌的 4 颗与未镶嵌的紫不被分解");

            // 紫 / 橙强化符石分解：必须选中要分解的符石（紫 16、橙 32），已镶嵌的不会被分解
            m2.AddStone(new RuneStone("jiqu", (int)RuneRarity.Orange));
            int rc, rv;
            m2.CountRareSalvage(out rc, out rv);
            Assert.AreEqual(2, rc, "未镶嵌的紫 + 橙共 2 颗");
            Assert.AreEqual(16 + 32, rv, "紫 16 + 32 = 48 强化石");

            // 只选中未镶嵌的紫：只分解这一颗，橙保留
            HashSet<RuneStone> sel = new HashSet<RuneStone>();
            sel.Add(m2.stones[4]);   // 未镶嵌的紫 jiqu
            int rareGained = m2.SalvageRareStones(sel);
            Assert.AreEqual(16, rareGained, "只分解选中的紫符石应获得 16 强化石");
            Assert.AreEqual(14 + 16, m2.materials);
            Assert.AreEqual(5, m2.stones.Count, "未选中的橙符石应保留");
            Assert.AreEqual(0, m2.SalvageRareStones(new HashSet<RuneStone>()), "空选择不分解任何符石");
            Assert.AreEqual(30, m2.materials);

            // 选中已镶嵌的紫 + 未镶嵌的橙：已镶嵌的不动，只分解橙（32）
            HashSet<RuneStone> sel2 = new HashSet<RuneStone>();
            sel2.Add(m2.stones[1]);   // 已镶嵌的紫
            RuneStone orange = null;
            for (int i = 0; i < m2.stones.Count; i++)
                if (m2.stones[i].RarityIndex == (int)RuneRarity.Orange) orange = m2.stones[i];
            Assert.IsNotNull(orange);
            sel2.Add(orange);
            int rareGained2 = m2.SalvageRareStones(sel2);
            Assert.AreEqual(32, rareGained2, "已镶嵌的紫不被分解，只分解选中的橙（32）");
            Assert.AreEqual(14 + 16 + 32, m2.materials);
            Assert.AreEqual(4, m2.stones.Count, "已镶嵌的 4 颗仍在，橙已被清除");

            MetaProgress m3 = new MetaProgress();
            Assert.IsTrue(m3.IsUnlocked(0));
            Assert.IsTrue(m3.IsUnlocked(1), "原型阶段 21 关全部开放，可自由选关");
            Assert.IsTrue(m3.IsUnlocked(MetaProgress.LevelCount - 1));
            Assert.IsFalse(m3.IsUnlocked(MetaProgress.LevelCount));
            Assert.IsFalse(m3.IsUnlocked(-1));
            m3.MarkCleared(0);
            Assert.IsTrue(m3.IsCleared(0));

            // Normalize：非法数据兜底
            MetaProgress m4 = new MetaProgress();
            m4.materials = -3;
            m4.weaponShards = -9;
            m4.spellShards = -4;
            m4.talentPoints = -2;
            m4.talentHp = 99;
            m4.weaponUnlocked = null;
            m4.weaponLevels = null;
            m4.spellUnlocked = null;
            m4.spellLevels = null;
            m4.stones = null;
            m4.cleared = null;
            m4.hardMode = true;
            m4.Normalize();
            Assert.AreEqual(0, m4.materials);
            Assert.AreEqual(0, m4.weaponShards);
            Assert.AreEqual(0, m4.spellShards);
            Assert.AreEqual(0, m4.talentPoints);
            Assert.AreEqual(MetaProgress.TalentHpMax, m4.talentHp, "天赋等级夹回上限");
            Assert.IsTrue(m4.IsWeaponUnlocked(0) && m4.IsWeaponUnlocked(1), "旧存档缺字段 → 回落默认解锁");
            Assert.IsFalse(m4.IsWeaponUnlocked(2));
            Assert.IsTrue(m4.IsSpellUnlocked(0) && m4.IsSpellUnlocked(1));
            Assert.IsFalse(m4.hardMode, "未通关全部 21 关时困难模式强制关闭");
            Assert.IsNotNull(m4.stones);
            Assert.AreEqual(MetaProgress.LevelCount, m4.cleared.Length);

            MetaProgress m5 = new MetaProgress();
            m5.stones.Add(new RuneStone("unknown", 3, true));   // 非法 id → 清掉
            m5.stones.Add(new RuneStone("zhuohen", 9, true));   // 稀有度越界 → 夹到橙
            m5.stones.Add(new RuneStone("zhuohen", 3, true));
            m5.stones.Add(new RuneStone("lianji", 3, true));
            m5.stones.Add(new RuneStone("jiji", 3, true));
            m5.Normalize();
            Assert.AreEqual(4, m5.stones.Count, "非法符石应被清掉");
            Assert.AreEqual(4, m5.stones[0].rarity, "稀有度越界应夹到橙（4）");
            Assert.AreEqual(3, m5.EquippedCount, "默认 3 槽：超出的镶嵌应被卸下");
        }

        // ==================================================================
        // 1b. 纯逻辑：3 章 × 7 关的关卡表结构
        // ==================================================================
        [Test]
        public void LevelDatabase_Has_21_Levels_ThreeChapters_SevenStages()
        {
            Assert.AreEqual(21, LevelDatabase.LevelCount);
            Assert.AreEqual(21, LevelDatabase.Levels.Length);

            for (int ch = 0; ch < LevelDatabase.ChapterCount; ch++)
            {
                int advance = 0, defend = 0, climb = 0;
                for (int st = 0; st < LevelDatabase.StagesPerChapter; st++)
                {
                    LevelDef def = LevelDatabase.Levels[LevelDatabase.IndexOf(ch, st)];
                    Assert.AreEqual(ch, def.chapter);
                    Assert.AreEqual(st, def.stage);
                    Assert.AreEqual(LevelDatabase.ChapterTitles[ch], def.chapterTitle);
                    Assert.AreEqual((ch + 1) + "-" + (st + 1), def.Code);
                    Assert.IsFalse(string.IsNullOrEmpty(def.name));
                    Assert.IsFalse(string.IsNullOrEmpty(def.description));
                    Assert.Greater(def.platforms.Count, 0, "每关都应有地形");

                    if (st == 3)
                    {
                        Assert.AreEqual(LevelType.Defend, def.type, "每章第 4 关是防守型");
                        Assert.AreEqual(0, def.spawns.Count, "防守关开局不预置敌人");
                        Assert.AreEqual(150f + ch * 15f, def.defendDuration, 0.01f, "防守关 150 / 165 / 180 秒");
                        Assert.AreEqual(12 + ch, def.defendMaxAlive, "同屏上限 12 / 13 / 14");
                        Assert.AreEqual(0, def.zones.Count, "防守关没有推进战区");
                        defend++;
                    }
                    else if (st == 6)
                    {
                        Assert.AreEqual(LevelType.Climb, def.type, "每章第 7 关是首领战");
                        Assert.AreEqual(0f, def.bossFeetY, 0.01f, "首领站在最下层地面上");
                        Assert.AreEqual(0, def.spawns.Count, "首领关不预置任何小怪，小怪只由首领召唤");
                        climb++;
                        for (int p = 0; p < def.platforms.Count; p++)
                        {
                            Assert.IsFalse(def.platforms[p].breakable, "首领关平台不可破坏");
                        }
                    }
                    else
                    {
                        Assert.AreEqual(LevelType.Advance, def.type, "其余关卡是推进型");
                        Assert.Less(def.finishX, def.width);
                        Assert.Greater(def.spawns.Count, 0);
                        Assert.AreEqual(3, def.zones.Count, "推进关 3 个遭遇战区");
                        int zoneEnemies = 0;
                        for (int z = 0; z < def.zones.Count; z++)
                        {
                            ZoneSpec zone = def.zones[z];
                            Assert.GreaterOrEqual(zone.TotalCount, 11, "每个战区名册 11 只以上（v5.2：1-1 为 11 / 11 / 12）");
                            Assert.AreEqual(zone.roster.Count, zone.TotalCount);
                            Assert.Greater(zone.lockX, zone.triggerX + 12f, "战区应有足够战斗空间");
                            if (z > 0) Assert.Greater(zone.lockX, def.zones[z - 1].lockX, "战区从左到右依次推进");
                            Assert.Less(zone.lockX, def.finishX + 0.01f, "战区右边界不越过出口");
                            zoneEnemies += zone.TotalCount;
                        }
                        Assert.AreEqual(def.spawns.Count, zoneEnemies, "spawns 应等于全部战区敌人总数");
                        Assert.GreaterOrEqual(def.spawns.Count, 34, "单关敌人总数 34 只以上（v5.2：1-1 最轻 34 只）");
                        advance++;
                    }
                }
                Assert.AreEqual(5, advance, "每章 5 关推进型");
                Assert.AreEqual(1, defend, "每章 1 关防守型");
                Assert.AreEqual(1, climb, "每章 1 关首领战");
            }

            // 第一章第一关：3 个遭遇战区共 34 只敌人（v5.2 从 46 只下调）+ 1 块可破坏高台
            Assert.AreEqual(34, LevelDatabase.Levels[0].spawns.Count);
            Assert.AreEqual(3, LevelDatabase.Levels[0].zones.Count, "推进关 3 个遭遇战区");
            int high = 0;
            foreach (PlatformSpec p in LevelDatabase.Levels[0].platforms) if (p.breakable) high++;
            Assert.AreEqual(1, high, "v5.0：1-1 每种地形仅 1 个（可破坏高台 1 块）");

            // 飞行怪只从第二章起出现：第一章推进关名册不含飞行怪，第二 / 三章包含
            for (int i = 0; i < LevelDatabase.Levels.Length; i++)
            {
                LevelDef lv = LevelDatabase.Levels[i];
                if (lv.type != LevelType.Advance) continue;
                bool hasFlyer = false;
                foreach (ZoneSpec z in lv.zones)
                    foreach (EnemyKind k in z.roster)
                        if (k == EnemyKind.Flyer) hasFlyer = true;
                if (lv.chapter == 0) Assert.IsFalse(hasFlyer, "第一章推进关不应出现飞行怪：" + lv.Code);
                else Assert.IsTrue(hasFlyer, "第二章起推进关应出现飞行怪：" + lv.Code);
            }

            // 全 21 关都至少有一条实心地面（不会一出生就掉出屏幕）
            for (int i = 0; i < LevelDatabase.Levels.Length; i++)
            {
                bool hasGround = false;
                foreach (PlatformSpec p in LevelDatabase.Levels[i].platforms)
                {
                    if (!p.oneWay && !p.breakable && p.height > 5f) { hasGround = true; break; }
                }
                Assert.IsTrue(hasGround, "第 " + i + " 关应有实心地面");
            }
        }

        // ==================================================================
        // 2. 纯逻辑：武器装填规则——装填时长按已用子弹数缩放（剩余越多越短）；装填中可用剩余子弹开火
        // ==================================================================
        [Test]
        public void WeaponRuntime_Reload_ScalesWithUsedBullets_AndFireDuringReload()
        {
            WeaponDef def = new WeaponDef
            {
                id = "t", displayName = "测试", kind = ProjectileKind.Bullet,
                damage = 10f, fireInterval = 0.1f, magSize = 4,
                reloadTime = 2.0f, reloadDelay = 0.3f,
                projectileSpeed = 10f, lifetime = 1f, projectileRadius = 0.1f
            };
            // 装填时长公式：整匣 2.0 秒 × 已用 / 4 → 用 1/2/3/4 发分别为 0.5 / 1.0 / 1.5 / 2.0 秒（严格递增）
            for (int used = 1; used <= 4; used++)
            {
                Assert.AreEqual(2.0f * used / 4f, WeaponRuntime.ReloadDuration(def, 4, used), 0.0001f, "已用 " + used + " 发对应装填时长");
                if (used > 1) Assert.Greater(WeaponRuntime.ReloadDuration(def, 4, used), WeaponRuntime.ReloadDuration(def, 4, used - 1), "已用越多装填越久（剩余越少越久）");
            }
            Assert.AreEqual(2.0f, WeaponRuntime.ReloadDuration(def, 4, 4), 0.0001f, "打空补满整匣 = 整匣装填时间");
            Assert.AreEqual(2.0f * 0.5f * 0.85f, WeaponRuntime.ReloadDuration(def, 4, 2, 0.85f), 0.0001f, "装填倍率（贯通 4 件 0.85）照常生效");

            WeaponRuntime w = new WeaponRuntime(def);
            Assert.IsTrue(w.CanFire);
            Assert.IsTrue(w.TryFire());
            Assert.IsFalse(w.TryFire(), "冷却中不能连发");
            Assert.AreEqual(3, w.Ammo);

            // 用掉 1 发：停火 0.3 秒后自动装填，时长 = 2.0 × 1/4 = 0.5 秒
            for (int i = 0; i < 20; i++) w.Tick(0.02f);   // 0.4s：超过冷却 0.1 与停火延迟 0.3
            Assert.IsTrue(w.IsReloading);
            Assert.AreEqual(1, w.ReloadBullets, "只补 1 发");
            Assert.AreEqual(0.5f, w.ReloadTotal, 0.001f, "已用 1 发 → 装填时长 0.5 秒");
            for (int i = 0; i < 30; i++) w.Tick(0.02f);   // 0.6s > 0.5s
            Assert.AreEqual(4, w.Ammo, "装填完成补满");
            Assert.IsFalse(w.IsReloading);

            // 用掉 2 发：装填时长 = 2.0 × 2/4 = 1.0 秒（比只补 1 发更久）
            w.Refill();
            Assert.IsTrue(w.TryFire());
            for (int i = 0; i < 6; i++) w.Tick(0.02f);    // 0.12s：冷却结束，停火延迟未到
            Assert.IsFalse(w.IsReloading, "停火延迟未到不自动装填");
            Assert.IsTrue(w.TryFire());
            Assert.AreEqual(2, w.Ammo);
            for (int i = 0; i < 20; i++) w.Tick(0.02f);   // 0.4s
            Assert.IsTrue(w.IsReloading);
            Assert.AreEqual(2, w.ReloadBullets);
            Assert.AreEqual(1.0f, w.ReloadTotal, 0.001f, "已用 2 发 → 装填时长 1.0 秒");
            for (int i = 0; i < 60; i++) w.Tick(0.02f);   // 1.2s
            Assert.AreEqual(4, w.Ammo);

            // 打空：立刻进入整匣装填（不等停火延迟），时长 = 2.0 秒（最长），空仓装填中不能开火
            w.Refill();
            Assert.IsTrue(w.TryFire());
            for (int i = 0; i < 6; i++) w.Tick(0.02f);
            Assert.IsTrue(w.TryFire());
            for (int i = 0; i < 6; i++) w.Tick(0.02f);
            Assert.IsTrue(w.TryFire());
            for (int i = 0; i < 6; i++) w.Tick(0.02f);
            Assert.IsTrue(w.TryFire());
            Assert.AreEqual(0, w.Ammo);
            Assert.IsTrue(w.IsReloading, "打空立刻进入装填");
            Assert.AreEqual(4, w.ReloadBullets);
            Assert.AreEqual(2.0f, w.ReloadTotal, 0.001f, "打空补满 = 整匣装填时间 2.0 秒");
            Assert.IsFalse(w.CanFire, "空仓装填中没有子弹，不能开火");
            Assert.IsFalse(w.TryFire());
            Assert.IsFalse(w.CanFireWhileReloading);

            // 装填中还有剩余子弹：可以开火（取消本次装填并消耗 1 发），之后按新的已用数重新装填
            w.Refill();
            Assert.IsTrue(w.TryFire());                    // 已用 1
            for (int i = 0; i < 6; i++) w.Tick(0.02f);
            w.ForceReload();                               // 手动装填：时长 2.0 × 1/4 = 0.5 秒
            Assert.IsTrue(w.IsReloading);
            Assert.AreEqual(0.5f, w.ReloadTotal, 0.001f);
            Assert.IsTrue(w.CanFireWhileReloading, "有剩余子弹时处于可开火装填状态");
            Assert.IsTrue(w.CanFire, "装填中仍有剩余子弹 → 可以开火");
            Assert.IsTrue(w.TryFire(), "装填中开火成功");
            Assert.AreEqual(2, w.Ammo, "消耗 1 发剩余子弹");
            Assert.IsFalse(w.IsReloading, "开火会取消本次装填");
            Assert.AreEqual(0f, w.ReloadTotal, 0.001f, "取消后装填进度清零");
            for (int i = 0; i < 20; i++) w.Tick(0.02f);   // 停火 0.4s → 重新装填（已用 2 发）
            Assert.IsTrue(w.IsReloading, "停火后重新开始装填");
            Assert.AreEqual(2, w.ReloadBullets, "重新装填按当前已用子弹数（2 发）");
            Assert.AreEqual(1.0f, w.ReloadTotal, 0.001f, "重新装填时长 = 2.0 × 2/4 = 1.0 秒");

            // 装填中打出最后一发：取消装填并立刻转入整匣装填（4 发 / 2.0 秒）
            w.Refill();
            Assert.IsTrue(w.TryFire());                    // 3
            for (int i = 0; i < 6; i++) w.Tick(0.02f);
            Assert.IsTrue(w.TryFire());                    // 2
            for (int i = 0; i < 6; i++) w.Tick(0.02f);
            w.ForceReload();                               // 已用 2 → 1.0 秒
            Assert.IsTrue(w.IsReloading);
            Assert.IsTrue(w.TryFire(), "装填中开火（剩 2 → 1）");
            Assert.AreEqual(1, w.Ammo);
            Assert.IsFalse(w.IsReloading);
            for (int i = 0; i < 6; i++) w.Tick(0.02f);
            w.ForceReload();                               // 已用 3 → 1.5 秒
            Assert.AreEqual(1.5f, w.ReloadTotal, 0.001f);
            Assert.IsTrue(w.TryFire(), "装填中打出最后一发");
            Assert.AreEqual(0, w.Ammo);
            Assert.IsTrue(w.IsReloading, "打空后立刻进入整匣装填");
            Assert.AreEqual(4, w.ReloadBullets);
            Assert.AreEqual(2.0f, w.ReloadTotal, 0.001f, "最后一发打出后按整匣 2.0 秒装填");

            // 装填倍率：贯通 4 件 0.85 → 用 1 发装填 0.5 × 0.85 = 0.425 秒
            WeaponRuntime wm = new WeaponRuntime(def, 0, 0.85f, 1f);
            Assert.IsTrue(wm.TryFire());
            for (int i = 0; i < 6; i++) wm.Tick(0.02f);
            wm.ForceReload();
            Assert.AreEqual(0.425f, wm.ReloadTotal, 0.001f, "装填时长吃贯通 4 件 0.85 倍率");
        }

        // ==================================================================
        // 3. 流程：营地 → 第一关 → 通关 → 回营地
        // ==================================================================
        [UnityTest]
        public IEnumerator Flow_Hub_To_AdvanceLevel_To_Hub()
        {
            yield return Boot();

            Assert.AreEqual(GameState.Hub, _gm.State);
            Assert.IsNull(PlayerController.Instance, "营地里不应该有玩家");

            _gm.StartLevel(0);
            yield return null;

            Assert.AreEqual(GameState.Playing, _gm.State);
            Assert.IsNotNull(PlayerController.Instance);
            Assert.AreEqual(0, Enemy.All.Count, "刚进关卡时场上不应有敌人");
            Assert.AreEqual(LevelDatabase.Levels[0].spawns.Count, _gm.Level.PendingSpawnCount, "第一关全部战区敌人应计入待出场数量");
            Assert.AreEqual(1, BreakablePlatform.All.Count, "v5.0：第一关每种地形仅 1 个（可破坏高台 1 块，不再重复）");
            Assert.AreEqual(0, _gm.Meta.materials);

            // 原地不动一小会儿：仍然不出怪
            yield return new WaitForSeconds(0.5f);
            Assert.AreEqual(0, Enemy.All.Count, "玩家没往右走之前不应出怪");
            Assert.AreEqual(0, _gm.Level.SpawnedTotal);

            // 向右走出一段距离 → 解锁出怪；再往右推进让镜头右侧扫过敌人配置点
            MovePlayerAway(LevelDatabase.Levels[0].playerStart.x + LevelManager.SpawnUnlockDistance + 0.2f);
            yield return null;
            yield return null;
            Assert.IsTrue(_gm.Level.SpawnsUnlocked, "向右走出一段距离后应解锁出怪");
            MovePlayerAway(20f);
            yield return null;
            yield return new WaitForSeconds(1.8f);
            Assert.Greater(Enemy.All.Count, 0, "向右推进后应从屏幕右侧开始出怪");
            Assert.Greater(_gm.Level.SpawnedTotal, 0);

            // 取消当前战区并清场，再传送到终点，等 LevelManager 判定通关
            _gm.Level.CancelPendingSpawns();
            Enemy.DestroyAll();
            yield return null;
            PlayerController.Instance.transform.position = new Vector3(LevelDatabase.Levels[0].finishX + 1f, 1.2f, 0f);
            yield return null;
            yield return null;

            Assert.AreEqual(GameState.Result, _gm.State);
            Assert.IsTrue(_gm.LastResultWon);
            Assert.IsTrue(_gm.Meta.IsCleared(0));
            Assert.IsTrue(_gm.Meta.IsUnlocked(1));

            _gm.EnterHub();
            yield return null;

            Assert.AreEqual(GameState.Hub, _gm.State);
            Assert.IsNull(PlayerController.Instance);
            Assert.AreEqual(0, Enemy.All.Count, "回营地后敌人应全部清理");
            Assert.AreEqual(0, BreakablePlatform.All.Count);
        }

        // ==================================================================
        // 4. 第二章：防守型，持续刷怪并计时通关
        // ==================================================================
        [UnityTest]
        public IEnumerator Level2_Defend_Spawns_Waves_And_Wins_On_Timer()
        {
            yield return Boot();
            _gm.StartLevel(LevelDatabase.IndexOf(0, 3));   // 1-4 防守型
            yield return null;

            Assert.AreEqual(LevelType.Defend, _gm.Level.Def.type);
            Assert.AreEqual(0, Enemy.All.Count, "防守关开局不应有预置敌人");

            // 刚进关卡：原地等一会儿也不出怪、不计时
            yield return new WaitForSeconds(0.5f);
            Assert.AreEqual(0, Enemy.All.Count, "刚进关卡不应出怪");
            Assert.AreEqual(0, _gm.Level.SpawnedTotal);
            Assert.AreEqual(0f, _gm.Level.SurviveTimer, 0.001f, "没往右走之前不应开始计时");

            // 向右走出一段距离：解锁出怪与计时
            MovePlayerAway(_gm.Level.Def.playerStart.x + LevelManager.SpawnUnlockDistance + 0.3f);
            yield return null;
            Assert.IsTrue(_gm.Level.SpawnsUnlocked, "向右走出一段距离后应解锁出怪");

            Time.timeScale = 6f;
            int guard = 0;
            float killTimer = 0f;
            while (_gm.State == GameState.Playing && guard < 600000)
            {
                // 测试期间保持玩家满血，避免被围殴致死影响计时验证
                PlayerController p = PlayerController.Instance;
                if (p != null && p.Health != null) p.Health.Heal(100f);

                // 每 0.9 秒清一次场，模拟玩家正常击杀，让刷怪器持续出怪
                killTimer += Time.deltaTime;
                if (killTimer >= 0.9f)
                {
                    killTimer = 0f;
                    if (Enemy.All.Count > 0) Enemy.DestroyAll();
                }
                yield return null;
                guard++;
            }
            Time.timeScale = 1f;

            Assert.AreEqual(GameState.Result, _gm.State, "守住 150 秒后应进入结算");
            Assert.IsTrue(_gm.LastResultWon, "防守关应判定为胜利");
            Assert.Greater(_gm.Level.SpawnedTotal, 60, "150 秒内应持续刷出大量敌人");
            Assert.LessOrEqual(Enemy.All.Count, LevelDatabase.Levels[LevelDatabase.IndexOf(0, 3)].defendMaxAlive + 1, "同屏敌人不应超过上限太多");
        }

        // ==================================================================
        // 5. 第三章：攀爬型，Boss 存在、无可破坏平台、击杀 Boss 通关
        // ==================================================================
        [UnityTest]
        public IEnumerator Level3_Climb_Boss_And_NoBreakablePlatforms()
        {
            yield return Boot();
            int climbIndex = LevelDatabase.IndexOf(0, 6);   // 1-7 攀爬型（Boss 关）
            _gm.StartLevel(climbIndex);
            yield return null;

            Assert.AreEqual(LevelType.Climb, _gm.Level.Def.type);
            Assert.IsNotNull(Enemy.Boss, "首领关应有首领");
            Assert.AreEqual(0, BreakablePlatform.All.Count, "首领关平台不可破坏（不能有可破坏高台）");
            Assert.AreEqual(1, Enemy.All.Count, "首领关开局只有首领本体，没有预置小怪");
            Assert.AreEqual(0, LevelDatabase.Levels[climbIndex].spawns.Count);

            // 直接击杀 Boss（跳过血条阶段）→ 应直接结算通关
            Enemy.Boss.Health.Kill();
            yield return null;

            Assert.AreEqual(GameState.Result, _gm.State);
            Assert.IsTrue(_gm.LastResultWon);
            Assert.IsTrue(_gm.Meta.IsCleared(climbIndex));
            Assert.IsNull(Enemy.Boss);
        }

        // ==================================================================
        // 6. 弹道：穿过平台、打高台累计破坏、命中台上敌人
        // ==================================================================
        [UnityTest]
        public IEnumerator Projectile_PassesPlatform_ChipsHighPlatform_AndHitsEnemy()
        {
            yield return Boot();
            yield return StartCleanLevel(0);

            Enemy shooter = Enemy.Spawn(EnemyKind.Shooter, new Vector2(18.5f, 4.4f));
            BreakablePlatform bp = null;
            foreach (BreakablePlatform p in BreakablePlatform.All)
            {
                if (Mathf.Abs(p.transform.position.x - 18.5f) < 0.2f) bp = p;
            }
            Assert.IsNotNull(bp, "应找到 (18.5, 4.4) 的高台");
            float hpBefore = bp.hp;
            yield return null;

            WeaponDef musket = WeaponDatabase.Guns[1];
            Projectile.Launch(musket, new Vector2(18.5f, 1.5f), Vector2.up, false);
            yield return new WaitForSeconds(0.6f);

            Assert.Less(bp.hp, hpBefore, "子弹穿过可破坏高台应累计破坏度");
            Assert.AreEqual(hpBefore - 1f, bp.hp, 0.001f, "同一发子弹只应扣 1 点破坏度");
            Assert.IsNotNull(shooter);
            Assert.IsTrue(shooter.IsAlive);
            // v5.2：1-1 怪物血量 ×0.75
            Assert.AreEqual(Enemy.ShooterBaseHp * LevelDatabase.Levels[0].enemyHpMul - WeaponDatabase.Guns[1].damage, shooter.Health.currentHp, 0.01f, "子弹应穿过高台命中台上的射手（1-1 血量 ×0.75）");
        }

        // ==================================================================
        // 7. 盾兵：正面 50% 伤害、背面全额、法术无视盾牌
        // ==================================================================
        [UnityTest]
        public IEnumerator Shield_FrontReduction_BackFull_SpellIgnoresShield()
        {
            yield return Boot();
            yield return StartCleanLevel(0);

            Enemy shield = Enemy.Spawn(EnemyKind.Shield, new Vector2(30f, 0f));
            yield return null;
            float shieldMax = Enemy.ShieldBaseHp * LevelDatabase.Levels[0].enemyHpMul;   // v5.2：1-1 血量 ×0.75
            Assert.AreEqual(shieldMax, shield.Health.currentHp, 0.01f);

            // 玩家在左边（x = 2），盾兵初始朝左 → 从左边打来的子弹（dirX = +1）是正面
            shield.TakeDamage(14f, DamageSource.Gun, 1f);
            Assert.AreEqual(shieldMax - 14f * Enemy.ShieldFrontMul, shield.Health.currentHp, 0.01f, "正面应只受 50% 伤害");

            // 从右边打来（dirX = -1）是背面 → 全额
            shield.TakeDamage(14f, DamageSource.Gun, -1f);
            Assert.AreEqual(shieldMax - 14f * Enemy.ShieldFrontMul - 14f, shield.Health.currentHp, 0.01f, "背面应吃全额伤害");

            // 法术无视盾牌
            shield.TakeDamage(10f, DamageSource.Spell, 1f);
            Assert.AreEqual(shieldMax - 14f * Enemy.ShieldFrontMul - 14f - 10f, shield.Health.currentHp, 0.01f, "法术无视盾牌");
        }

        // ==================================================================
        // 8. 玩家腾空时怪物不再待命：继续追击（跳跃不能甩掉怪物）
        // ==================================================================
        [UnityTest]
        public IEnumerator Enemies_Keep_Chasing_While_Player_Airborne()
        {
            yield return Boot();
            yield return StartCleanLevel(0);

            PlayerController p = PlayerController.Instance;
            Enemy rusher = Enemy.Spawn(EnemyKind.Rusher, new Vector2(13f, 0f));
            yield return new WaitForSeconds(0.2f);

            float x0 = rusher.transform.position.x;
            Assert.Less(x0, 13f, "玩家在地面时冲锋兵应追过来");

            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();
            float airStart = Time.time;
            float xAirRef = 0f;
            bool tookRef = false;
            while (Time.time - airStart < 0.4f)
            {
                prb.SetVelocity(new Vector2(0f, 8f));   // 每帧给一个向上速度，保持腾空
                yield return null;
                // 跳过最开始一两帧（脚本执行顺序可能导致 IsGrounded 晚一帧更新）
                if (!tookRef && Time.time - airStart > 0.08f) { xAirRef = rusher.transform.position.x; tookRef = true; }
            }
            Assert.IsFalse(p.IsGrounded, "测试期间玩家应在空中");
            float xAirEnd = rusher.transform.position.x;
            Assert.Less(xAirEnd, xAirRef - 0.2f, "玩家腾空时怪物应继续追击，不再原地待命");

            // 落地后继续追到身边：怪物没有因为玩家跳过而脱战
            float t0 = Time.time;
            while (!p.IsGrounded && Time.time - t0 < 3f)
            {
                p.Health.Heal(100f);
                yield return null;
            }
            float chaseStart = Time.time;
            while (Mathf.Abs(rusher.transform.position.x - p.transform.position.x) > 1.2f && Time.time - chaseStart < 5f)
            {
                p.Health.Heal(100f);
                yield return null;
            }
            Assert.Less(Mathf.Abs(rusher.transform.position.x - p.transform.position.x), 1.2f,
                "玩家落地后怪物应追到身边");
        }

        // ==================================================================
        // 9. 抛物线投掷求解器：落点精确、顶点位于起点与落点之间
        // ==================================================================
        [Test]
        public void ThrowSolver_Solution_LandsExactly_WithAxisBetween()
        {
            float g = SpellDatabase.ThrowGravity;
            Vector2[] starts = { new Vector2(2f, 0.9f), new Vector2(10f, 3f), new Vector2(30f, 1f), new Vector2(12f, 20f), new Vector2(5f, 0.9f) };
            Vector2[] lands = { new Vector2(12f, 0f), new Vector2(16f, 0f), new Vector2(22f, 0f), new Vector2(20f, 16f), new Vector2(5f, 4.5f) };
            for (int i = 0; i < starts.Length; i++)
            {
                Vector2 s = starts[i], l = lands[i];
                float flight;
                Vector2 v = ThrowSolver.Solve(s, l, g, out flight);
                Assert.Greater(flight, 0.5f);

                Vector2 end = ThrowSolver.PositionAt(s, v, g, flight);
                Assert.AreEqual(l.x, end.x, 0.002f, "落点 x 应精确命中");
                Assert.AreEqual(l.y, end.y, 0.002f, "落点 y 应精确命中");

                Vector2 vertex = ThrowSolver.Vertex(s, v, g, flight);
                if (Mathf.Abs(l.x - s.x) > 0.5f)
                {
                    Assert.IsTrue(Mathf.Min(s.x, l.x) < vertex.x && vertex.x < Mathf.Max(s.x, l.x),
                        "顶点（对称轴）应严格位于起点与落点之间");
                    Assert.Greater(vertex.y, Mathf.Max(s.y, l.y) + 0.005f, "弧线应高于起点与落点");
                    Assert.IsTrue(ThrowSolver.IsAxisBetween(s, l, v, g, flight));
                }

                Vector2[] pts = ThrowSolver.Sample(s, v, g, flight, 20);
                Assert.AreEqual(l.x, pts[19].x, 0.002f);
                Assert.AreEqual(l.y, pts[19].y, 0.002f);
            }
        }

        // ==================================================================
        // 10. 投掷瞄准：抛物线经过准星，落点在准星下方平台上，二者同在一条线上
        // ==================================================================
        [UnityTest]
        public IEnumerator ThrowLanding_And_AimGuide_Straight_And_Parabolic()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            LevelManager level = _gm.Level;
            AimGuide guide = AimGuide.Instance;
            Assert.IsNotNull(guide, "玩家身上应挂有 AimGuide 组件");
            PlayerShooter shooter = PlayerShooter.Instance;
            Assert.IsNotNull(shooter);

            // ---------- 2) 炸药：抛物线穿过准星，再落在准星下方平台上 ----------
            SelectWeapon(3);
            Vector2 cursor = new Vector2(10f, 1.8f);
            guide.ComputePreview(cursor);
            Assert.IsTrue(guide.Visible);
            Assert.IsTrue(guide.IsThrow, "炸药应显示抛物线轨迹");
            Assert.IsTrue(guide.ShowLanding);
            Assert.IsTrue(guide.CursorOnArc, "抛物线应精确穿过鼠标准星");
            Assert.AreEqual(cursor.x, guide.Cursor.x, 0.001f);
            Assert.AreEqual(cursor.y, guide.Cursor.y, 0.001f);

            WeaponDef bomb = WeaponDatabase.Guns[3];
            float g = 9.81f * bomb.gravityScale;
            Vector2 origin = PlayerController.Instance.ThrowOrigin;
            ThrowSolver.Solution sol = level.ResolveThrow(origin, cursor, g);
            Assert.IsTrue(sol.cursorOnArc, "正常瞄准时准星应在抛物线上");
            Assert.AreEqual(0f, sol.landing.y, 0.01f, "落点应在地面顶面");
            Assert.Greater(sol.landing.x, cursor.x, "落点应在准星右下方（下降段之后才落地）");
            Assert.LessOrEqual(sol.landing.x, 21.7f + 0.001f, "落点必须落在平台范围内");
            Assert.Greater(sol.cursorTime, 0f);
            Assert.Less(sol.cursorTime, sol.flightTime, "准星在落点之前");
            Assert.Less(sol.VelocityAtCursor.y, 0f, "准星应位于抛物线的下降段");

            // 准星与落点都在同一条解析抛物线上
            Vector2 atCursor = ThrowSolver.PositionAt(sol.origin, sol.velocity, sol.gravity, sol.cursorTime);
            Vector2 atLanding = ThrowSolver.PositionAt(sol.origin, sol.velocity, sol.gravity, sol.flightTime);
            Assert.AreEqual(cursor.x, atCursor.x, 0.002f, "准星 x 应在抛物线上");
            Assert.AreEqual(cursor.y, atCursor.y, 0.002f, "准星 y 应在抛物线上");
            Assert.AreEqual(sol.landing.x, atLanding.x, 0.002f, "落点 x 应在抛物线上");
            Assert.AreEqual(sol.landing.y, atLanding.y, 0.002f, "落点 y 应在抛物线上");
            Assert.IsTrue(ThrowSolver.IsAxisBetween(sol.origin, sol.landing, sol.velocity, sol.gravity, sol.flightTime),
                "起点与落点应分居对称轴两侧");

            Vector2 vertex = ThrowSolver.Vertex(sol.origin, sol.velocity, sol.gravity, sol.flightTime);
            Assert.Less(vertex.x, cursor.x, "顶点应在准星左侧（准星在下降段）");
            Assert.Greater(vertex.y, cursor.y, "弧线顶点应高于准星");

            // 预览虚线与解算一致：首点=出手点、末点=落点、中间精确包含准星点
            Assert.AreEqual(sol.landing.x, guide.Landing.x, 0.001f);
            Assert.AreEqual(sol.landing.y, guide.Landing.y, 0.001f);
            Vector2[] pts = guide.Points;
            Assert.Greater(pts.Length, 10);
            Assert.AreEqual(origin.x, pts[0].x, 0.001f, "抛物线起点应是出手点");
            Assert.AreEqual(origin.y, pts[0].y, 0.001f);
            Assert.AreEqual(guide.Landing.x, pts[pts.Length - 1].x, 0.001f, "抛物线末点应等于落点 x");
            Assert.AreEqual(guide.Landing.y, pts[pts.Length - 1].y, 0.001f, "抛物线末点应等于落点 y");
            Assert.Greater(guide.CursorIndex, 0, "准星点应位于起点之后");
            Assert.Less(guide.CursorIndex, pts.Length - 1, "准星点应位于落点之前");
            Assert.AreEqual(cursor.x, pts[guide.CursorIndex].x, 0.0005f, "预览折线必须经过准星 x");
            Assert.AreEqual(cursor.y, pts[guide.CursorIndex].y, 0.0005f, "预览折线必须经过准星 y");

            float apexY = float.NegativeInfinity;
            int apexIndex = 0;
            for (int i = 0; i < pts.Length; i++)
            {
                if (pts[i].y > apexY) { apexY = pts[i].y; apexIndex = i; }
            }
            Assert.Greater(apexIndex, 0, "顶点不应在起点");
            Assert.Less(apexIndex, guide.CursorIndex, "顶点应在准星之前（准星在下降段）");
            Assert.Greater(pts[apexIndex].x, pts[0].x, "起点应在对称轴左侧");
            Assert.Greater(pts[apexIndex].y, cursor.y + 0.2f, "抛物线应有明显弧度");

            // ---------- 3) 直线弹道：弓箭显示直线瞄准线 ----------
            SelectWeapon(0);
            guide.ComputePreview(new Vector2(10f, 2f));
            Assert.IsTrue(guide.Visible);
            Assert.IsFalse(guide.IsThrow, "弓箭应显示直线弹道瞄准线");
            Assert.IsFalse(guide.ShowLanding);
            Vector2[] line = guide.Points;
            Assert.Greater(line.Length, 5);
            Vector2 lineDir = (line[line.Length - 1] - line[0]).normalized;
            for (int i = 1; i < line.Length - 1; i++)
            {
                float cross = Mathf.Abs((line[i].x - line[0].x) * lineDir.y - (line[i].y - line[0].y) * lineDir.x);
                Assert.Less(cross, 0.001f, "直线弹道的采样点应共线");
            }

            // ---------- 4) 法术槽：寒霜是抛物线（穿准星），火球是直线 ----------
            SpellCaster caster = SpellCaster.Instance;
            shooter.CycleSpell();   // 火球 → 寒霜
            Assert.AreEqual(SpellId.Frost, caster.Current.id);
            Vector2 frostCursor = new Vector2(10f, 1.2f);
            guide.ComputePreview(frostCursor);
            Assert.IsTrue(guide.Visible);
            Assert.IsTrue(guide.IsThrow, "寒霜应显示抛物线轨迹");
            Assert.IsTrue(guide.ShowLanding);
            Assert.IsTrue(guide.CursorOnArc, "寒霜抛物线也应穿过准星");

            Vector2 frostCursorClamped = caster.ClampToLevel(frostCursor);
            ThrowSolver.Solution frostSol = level.ResolveThrow(origin, frostCursorClamped, SpellDatabase.ThrowGravity);
            Assert.IsTrue(frostSol.cursorOnArc);
            Assert.AreEqual(0f, frostSol.landing.y, 0.01f, "寒霜落点应在地面顶面");
            Assert.Greater(frostSol.landing.x, frostCursorClamped.x);
            Assert.AreEqual(frostSol.landing.x, guide.Landing.x, 0.001f);
            Assert.AreEqual(frostSol.landing.y, guide.Landing.y, 0.001f);
            pts = guide.Points;
            Assert.AreEqual(guide.Landing.x, pts[pts.Length - 1].x, 0.001f, "寒霜抛物线末点应等于落点");
            Assert.AreEqual(guide.Landing.y, pts[pts.Length - 1].y, 0.001f);
            Assert.Greater(guide.CursorIndex, 0);
            Assert.Less(guide.CursorIndex, pts.Length - 1);
            Assert.AreEqual(frostCursorClamped.x, pts[guide.CursorIndex].x, 0.0005f, "寒霜预览必须经过准星 x");
            Assert.AreEqual(frostCursorClamped.y, pts[guide.CursorIndex].y, 0.0005f, "寒霜预览必须经过准星 y");

            shooter.CycleSpell();   // 寒霜 → 磐岩
            shooter.CycleSpell();   // 磐岩 → 毒药
            shooter.CycleSpell();   // 毒药 → 火球
            Assert.AreEqual(SpellId.Fireball, caster.Current.id);
            Vector2 fireCursor = new Vector2(8f, 1f);
            guide.ComputePreview(fireCursor);
            Assert.IsTrue(guide.Visible);
            Assert.IsFalse(guide.IsThrow, "火球应显示直线预览");
            Assert.IsTrue(guide.ShowLanding, "火球应标记落点");
            Vector2 clamped = caster.ClampCastTarget(fireCursor);
            Assert.AreEqual(clamped.x, guide.Landing.x, 0.001f);
            Assert.AreEqual(clamped.y, guide.Landing.y, 0.001f);

            // ---------- 5) 落点跟随准星平滑移动，不黏在平台边缘（在右侧地面段测试，避开高台） ----------
            MovePlayerAway(19f);
            yield return null;
            Vector2 nearOrigin = PlayerController.Instance.ThrowOrigin;

            float prevLandingX = 0f;
            float prevStep = -1f;
            for (int k = 0; k < 5; k++)
            {
                Vector2 sweepCursor = new Vector2(20f + k * 0.2f, 1f);
                ThrowSolver.Solution sweep = level.ResolveThrow(nearOrigin, sweepCursor, g);
                Assert.IsTrue(sweep.cursorOnArc, "准星应在抛物线上");
                Assert.IsTrue(sweep.onGround, "准星还在平台上方时落点应在平台上");
                if (k > 0)
                {
                    Assert.Greater(sweep.landing.x, prevLandingX + 0.05f,
                        "落点应随准星平滑右移，不能黏在平台边缘（x=" + sweepCursor.x + " 时落点 x=" + sweep.landing.x + "）");
                    float step = sweep.landing.x - prevLandingX;
                    if (prevStep > 0f)
                    {
                        Assert.Less(Mathf.Abs(step - prevStep), 0.08f, "相邻落点步长应连续平滑（无突跳 / 无平台吸附）");
                    }
                    prevStep = step;
                }
                prevLandingX = sweep.landing.x;
            }

            // ---------- 6) 落点越过平台边缘 → 掉出平台（onGround=false，判定为死亡） ----------
            Vector2 offCursor = new Vector2(22f, 1f);     // 地面右缘 x=22，这条弧线会越过边缘掉进缺口
            ThrowSolver.Solution offSol = level.ResolveThrow(nearOrigin, offCursor, g);
            Assert.IsTrue(offSol.cursorOnArc, "准星仍应在抛物线上");
            Assert.IsFalse(offSol.onGround, "落点越过平台边缘时应掉出平台（onGround=false）");
            Assert.Less(offSol.landing.y, -1.4f, "掉出平台的落点应在死亡高度附近，而不是被硬夹在平台边缘");
            Assert.Greater(offSol.landing.x, 22f, "轨迹应越过平台右缘继续下落");
            Assert.Less(offSol.cursorTime, offSol.flightTime, "准星在掉出之前");

            SelectWeapon(3);
            guide.ComputePreview(offCursor);
            Assert.IsTrue(guide.Visible && guide.IsThrow);
            Assert.IsFalse(guide.ShowLanding, "掉出平台时不应再画平台上的落点标记");
        }

        // ==================================================================
        // 11. 炸药实际弹道：沿「穿准星」的抛物线飞行，在落点平台爆炸并造成伤害
        // ==================================================================
        [UnityTest]
        public IEnumerator Bomb_Ballistic_Lands_At_Snapped_Point_And_Damages()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            LevelManager level = _gm.Level;

            MovePlayerAway(8f);
            yield return null;
            Enemy target = Enemy.Spawn(EnemyKind.Shooter, new Vector2(14f, 0f));
            target.Health.Init(200f);
            yield return null;

            Vector2 cursor = new Vector2(14f, 1.2f);
            WeaponDef bomb = WeaponDatabase.Guns[3];
            Vector2 origin = PlayerController.Instance.ThrowOrigin;
            float g = 9.81f * bomb.gravityScale;
            ThrowSolver.Solution sol = level.ResolveThrow(origin, cursor, g);
            Assert.IsTrue(sol.cursorOnArc, "准星应在抛物线上");
            Assert.AreEqual(0f, sol.landing.y, 0.01f, "落点应在地面顶面");
            Assert.Greater(sol.landing.x, cursor.x, "落点应在准星右下方");
            Assert.LessOrEqual(sol.landing.x, 21.7f + 0.001f);
            Assert.Less(Mathf.Abs(target.Center.x - sol.landing.x), bomb.splashRadius, "敌人应在落点爆炸范围内");
            Assert.IsTrue(ThrowSolver.IsAxisBetween(origin, sol.landing, sol.velocity, g, sol.flightTime),
                "起点与落点应分居对称轴两侧");

            float flight = sol.flightTime;
            Projectile p = Projectile.LaunchThrown(bomb, sol, 1f);
            Assert.IsNotNull(p);

            // 飞到一半：还在空中、高于出手点、尚未到达落点（确实走的是抛物线）
            yield return new WaitForSeconds(flight * 0.5f);
            Assert.IsTrue(p != null, "半程时炸弹仍在空中");
            Assert.Greater(p.transform.position.y, origin.y, "飞行中途炸弹应高于出手点");
            Assert.Less(p.transform.position.x, sol.landing.x, "飞行中途应还没到落点");

            // 落地：在落点平台爆炸，命中落点附近的射手
            yield return new WaitForSeconds(flight * 0.5f + 0.35f);
            Assert.IsTrue(p == null, "落地后炸弹应销毁");
            Assert.AreEqual(200f - bomb.damage, target.Health.currentHp, 0.05f, "落点爆炸应造成 56 伤害");
            Assert.IsTrue(target.IsAlive);
        }

        // ==================================================================
        // 11b. 投掷物可以从平台下方穿过平台（炸药 / 法术瓶），再落在平台顶面
        // ==================================================================
        [UnityTest]
        public IEnumerator ThrownProjectile_PassesThroughPlatformFromBelow()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            LevelManager level = _gm.Level;

            // 站在薄平台（中心 x=12，顶面 y=2.4，宽 5）正下方，把准星瞄到平台上方
            MovePlayerAway(12f);
            yield return null;
            Enemy onPlat = Enemy.Spawn(EnemyKind.Shooter, new Vector2(12.8f, 2.4f));
            onPlat.Health.Init(200f);
            yield return new WaitForSeconds(0.3f);   // 等它落到平台顶面站稳

            Vector2 cursor = new Vector2(12.5f, 5.5f);
            WeaponDef bomb = WeaponDatabase.Guns[3];
            Vector2 origin = PlayerController.Instance.ThrowOrigin;
            float g = 9.81f * bomb.gravityScale;
            ThrowSolver.Solution sol = level.ResolveThrow(origin, cursor, g);
            Assert.IsTrue(sol.cursorOnArc, "准星应在抛物线上");
            Assert.AreEqual(2.4f, sol.landing.y, 0.01f, "落点应是薄平台顶面（准星下方最近的平台）");
            Assert.IsTrue(sol.landing.x >= 9.8f - 0.001f && sol.landing.x <= 14.2f + 0.001f,
                "落点应在薄平台范围内，实际 x=" + sol.landing.x);
            Assert.Greater(sol.landing.y, origin.y, "出手点在平台下方");

            Projectile p = Projectile.LaunchThrown(bomb, sol, 1f);
            Assert.IsNotNull(p);
            bool passedAbovePlatform = false;
            float t0 = Time.time;
            while (p != null && Time.time - t0 < sol.flightTime + 0.5f)
            {
                yield return null;
                if (p != null && p.transform.position.y > 2.75f) passedAbovePlatform = true;
            }
            Assert.IsTrue(passedAbovePlatform, "炸药应穿过薄平台继续上升（不能在平台下方/板内提前爆炸）");
            yield return new WaitForSeconds(0.35f);
            Assert.IsTrue(p == null, "炸药最终应在落点平台爆炸并销毁");
            Assert.AreEqual(200f - bomb.damage, onPlat.Health.currentHp, 0.05f, "平台上的敌人应吃到落点爆炸伤害");

            // 法术瓶同样能穿过平台下方，最终落在平台顶面
            Enemy.DestroyAll();
            MovePlayerAway(12f);
            yield return null;
            SpellCaster caster = SelectSpell(SpellId.Frost);
            Vector2 bottleCursor = new Vector2(12.5f, 5.5f);
            Vector2 bOrigin = PlayerController.Instance.ThrowOrigin;
            ThrowSolver.Solution bottleSol = level.ResolveThrow(bOrigin, bottleCursor, SpellDatabase.ThrowGravity);
            Assert.IsTrue(bottleSol.cursorOnArc);
            Assert.AreEqual(2.4f, bottleSol.landing.y, 0.01f, "寒霜法术瓶落点应在薄平台顶面");
            Assert.IsTrue(caster.TryCast(bottleCursor), "寒霜应施放成功");
            Assert.AreEqual(1, SpellBottle.All.Count);
            Assert.AreEqual(bottleSol.landing.x, SpellBottle.All[0].Landing.x, 0.001f);
            Assert.AreEqual(2.4f, SpellBottle.All[0].Landing.y, 0.001f);

            float maxY = 0f;
            float bStart = Time.time;
            while (Time.time - bStart < bottleSol.flightTime + SpellDatabase.FrostFormDelay + 0.3f)
            {
                yield return null;
                if (SpellBottle.All.Count > 0) maxY = Mathf.Max(maxY, SpellBottle.All[0].transform.position.y);
            }
            Assert.Greater(maxY, 4.0f, "法术瓶应穿过平台下方升到平台上方再落下");
            Assert.AreEqual(1, Iceberg.All.Count, "法术瓶落地后应生成冰山");
            Assert.AreEqual(bottleSol.landing.x, Iceberg.All[0].RangeCenter.x, 0.05f, "冰山应生成在落点");
        }

        // ==================================================================
        // 11c. 投掷物落点掉出平台：判定为死亡（炸药不爆炸、法术瓶不生成效果）
        // ==================================================================
        [UnityTest]
        public IEnumerator ThrownProjectile_OffPlatform_Dies()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            LevelManager level = _gm.Level;

            // 玩家站在地面右段（x=19，地面右缘 x=22），准星瞄向右缘外的缺口
            MovePlayerAway(19f);
            yield return null;

            Vector2 cursor = new Vector2(22f, 1.0f);
            WeaponDef bomb = WeaponDatabase.Guns[3];
            Vector2 origin = PlayerController.Instance.ThrowOrigin;
            float g = 9.81f * bomb.gravityScale;
            ThrowSolver.Solution sol = level.ResolveThrow(origin, cursor, g);
            Assert.IsTrue(sol.cursorOnArc, "准星应在抛物线上");
            Assert.IsFalse(sol.onGround, "轨迹越过地面右缘后应掉出平台");
            Assert.Less(sol.landing.y, -1.4f, "持续下落到死亡高度");
            Assert.Greater(sol.landing.x, 22f, "落点应在缺口里");

            // 瞄准预览：仍显示抛物线，但不显示平台落点
            PlayerShooter shooter = PlayerShooter.Instance;
            SelectWeapon(3);
            AimGuide guide = AimGuide.Instance;
            guide.ComputePreview(cursor);
            Assert.IsTrue(guide.Visible && guide.IsThrow);
            Assert.IsFalse(guide.ShowLanding, "掉出平台时不应标记平台落点");

            // 炸药：沿轨迹一直飞到死亡高度才销毁（途中不能因为碰到地面/平台提前爆炸）
            Projectile p = Projectile.LaunchThrown(bomb, sol, 1f);
            Assert.IsNotNull(p);
            yield return new WaitForSeconds(sol.flightTime - 0.12f);
            Assert.IsTrue(p != null, "到达死亡高度之前炸药应仍在飞行（没有提前爆炸）");
            Assert.Less(p.transform.position.y, 0f, "临近死亡时炸药应已掉到地面以下");
            yield return new WaitForSeconds(0.4f);
            Assert.IsTrue(p == null, "掉出平台后炸药应被判定死亡并销毁");

            // 法术瓶：掉出平台后销毁，不生成冰山
            Enemy.DestroyAll();
            MovePlayerAway(19f);
            yield return null;
            SpellCaster caster = SelectSpell(SpellId.Frost);
            Vector2 fOrigin = PlayerController.Instance.ThrowOrigin;
            ThrowSolver.Solution bottleSol = level.ResolveThrow(fOrigin, cursor, SpellDatabase.ThrowGravity);
            Assert.IsFalse(bottleSol.onGround, "法术瓶同样会掉出平台");
            Assert.IsTrue(caster.TryCast(cursor));
            Assert.AreEqual(1, SpellBottle.All.Count);
            yield return new WaitForSeconds(bottleSol.flightTime + SpellDatabase.FrostFormDelay + 0.3f);
            Assert.AreEqual(0, SpellBottle.All.Count, "掉出平台后法术瓶应销毁");
            Assert.AreEqual(0, Iceberg.All.Count, "掉出平台的法术瓶不应生成冰山");
        }

        // ==================================================================
        // 11d. 角色掉出屏幕：判定为死亡（走失败结算，无视无敌帧）
        // ==================================================================
        [UnityTest]
        public IEnumerator Player_FallingOutOfScreen_Dies()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            Assert.AreEqual(GameState.Playing, _gm.State);

            PlayerController p = PlayerController.Instance;
            Assert.IsNotNull(p);

            // 把角色放到第一章地面缺口（x∈(22, 25.5)）上方让它自由下落；先给 5 秒无敌，验证掉出屏幕无视无敌帧
            p.transform.position = new Vector3(23.75f, 3f, 0f);
            Rigidbody2D rb = p.GetComponent<Rigidbody2D>();
            if (rb != null) rb.SetVelocity(Vector2.zero);
            p.Health.GrantInvulnerability(5f);

            float t0 = Time.time;
            while (_gm.State == GameState.Playing && Time.time - t0 < 4f)
            {
                yield return null;
            }

            Assert.AreEqual(GameState.Result, _gm.State, "角色掉出屏幕后应进入结算");
            Assert.IsFalse(_gm.LastResultWon, "掉出屏幕应判定为失败（死亡）");
            Assert.IsTrue(p.Health.IsDead, "角色应被标记为死亡");
            Assert.Less(p.transform.position.y, LevelManager.FallDeathY + 0.8f, "触发死亡时角色应在屏幕下沿之外");
        }

        // ==================================================================
        // 12. 投掷法术（寒霜 / 磐岩 / 毒药）：法术瓶抛物线穿过准星 + 落点结算 + 满级被动
        // ==================================================================
        /// <summary>测试辅助：把指定全局武器放进当前 2 个武器栏位之一并选中它。</summary>
        private static PlayerShooter SelectWeapon(int weaponId)
        {
            PlayerShooter shooter = PlayerShooter.Instance;
            MetaProgress meta = GameManager.Instance.Meta;
            if (meta.weaponLoadout == null) meta.weaponLoadout = new List<int>();
            if (!meta.weaponLoadout.Contains(weaponId))
            {
                int other = weaponId == 0 ? 1 : 0;
                meta.weaponLoadout = new List<int> { weaponId, other };
                shooter.RefreshLoadout();
                if (RuneRuntime.Instance != null) RuneRuntime.Instance.RefreshLoadout();
            }
            for (int slot = 0; slot < shooter.GunCount; slot++)
            {
                if (shooter.GetGunId(slot) == weaponId) { shooter.SelectSlot(slot); break; }
            }
            return shooter;
        }

        private static SpellCaster SelectSpell(SpellId id)
        {
            SpellCaster c = SpellCaster.Instance;
            MetaProgress meta = GameManager.Instance.Meta;
            int target = (int)id;
            if (meta.spellLoadout == null) meta.spellLoadout = new List<int>();
            if (!meta.spellLoadout.Contains(target))
            {
                int other = target == 0 ? 1 : 0;
                meta.spellLoadout = new List<int> { target, other };
                c.RefreshLoadout();
            }
            for (int slot = 0; slot < c.SlotCount; slot++)
            {
                if (c.GetSpellId(slot) == target) { c.SelectSlot(slot); break; }
            }
            c.ResetCooldowns();
            return c;
        }

        [UnityTest]
        public IEnumerator Spells_Fireball_Frost_Rock_Poison_And_MaxPassives()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            SpellWorld world = SpellWorld.Instance;
            Assert.IsNotNull(world);
            LevelManager level = _gm.Level;

            // ---------- 火球：直线弹道，准星处爆炸 ----------
            MovePlayerAway(70f);
            yield return null;
            int before = Enemy.All.Count;
            Enemy.Spawn(EnemyKind.Shooter, new Vector2(12f, 0f));
            world.Enqueue(SpellId.Fireball, new Vector2(12f, 0.6f), 1f, false);
            yield return new WaitForSeconds(0.3f);
            Assert.AreEqual(before, Enemy.All.Count, "24 血的射手应被 46 伤害的火球击杀");

            // ---------- 寒霜：法术瓶飞向落点 → 成形冰冻 → 解冻造成 26 伤害 ----------
            Enemy.DestroyAll();
            MovePlayerAway(16f);
            yield return null;
            Enemy frostTarget = Enemy.Spawn(EnemyKind.Shooter, new Vector2(20f, 0f));
            frostTarget.Health.Init(100f);
            yield return null;
            SpellCaster caster = SelectSpell(SpellId.Frost);
            Vector2 cursor = new Vector2(20f, 0.6f);
            Vector2 fOrigin = PlayerController.Instance.ThrowOrigin;
            ThrowSolver.Solution frostSol = level.ResolveThrow(fOrigin, cursor, SpellDatabase.ThrowGravity);
            float flight = frostSol.flightTime;
            Assert.IsTrue(frostSol.cursorOnArc, "准星应在抛物线上");
            Assert.AreEqual(0f, frostSol.landing.y, 0.01f, "寒霜落点应在正下方地面顶面");
            Assert.Greater(frostSol.landing.x, cursor.x, "落点应在准星右下方");
            Assert.IsTrue(caster.TryCast(cursor), "寒霜应施放成功");
            Assert.AreEqual(1, SpellBottle.All.Count, "施放后应生成沿抛物线飞行的法术瓶");
            Assert.AreEqual(frostSol.landing.x, SpellBottle.All[0].Landing.x, 0.001f, "法术瓶的落点应是平台上的落点");
            Assert.AreEqual(frostSol.landing.y, SpellBottle.All[0].Landing.y, 0.001f);
            Assert.Greater(SpellBottle.All[0].FlightTime, 0.45f, "法术瓶应有一段滞空时间（v5.6 加速后最短 0.85 / 1.5 ≈ 0.57 秒）");

            yield return new WaitForSeconds(flight + SpellDatabase.FrostFormDelay + 0.25f);
            Assert.AreEqual(0, SpellBottle.All.Count, "法术瓶落地后应消失");
            Assert.AreEqual(1, Iceberg.All.Count, "落地后应生成冰山");
            Assert.AreEqual(frostSol.landing.x, Iceberg.All[0].RangeCenter.x, 0.05f, "冰山应生成在落点（不是悬空的鼠标位置）");
            Assert.IsTrue(Iceberg.All[0].Formed);
            Assert.IsTrue(frostTarget.IsFrozen, "冰山成形后范围内的敌人应被冰冻");
            yield return new WaitForSeconds(2.9f);
            Assert.AreEqual(74f, frostTarget.Health.currentHp, 0.1f, "冰冻结束时造成 26 伤害");
            Assert.IsFalse(frostTarget.IsFrozen);
            Assert.AreEqual(0, Iceberg.All.Count, "自然结束后冰山应消失");

            // ---------- 寒霜满级被动：冰山可攻击，提前打碎双倍伤害（52） ----------
            _gm.Meta.spellLevels[(int)SpellId.Frost] = MetaProgress.MaxWeaponLv;   // 只把寒霜升满级
            Enemy.DestroyAll();
            MovePlayerAway(21.5f);
            yield return null;
            Enemy frostTarget2 = Enemy.Spawn(EnemyKind.Shooter, new Vector2(26f, 0f));
            frostTarget2.Health.Init(200f);
            yield return null;
            caster = SelectSpell(SpellId.Frost);
            cursor = new Vector2(26f, 0.6f);
            frostSol = level.ResolveThrow(PlayerController.Instance.ThrowOrigin, cursor, SpellDatabase.ThrowGravity);
            flight = frostSol.flightTime;
            Assert.IsTrue(caster.TryCast(cursor));
            yield return new WaitForSeconds(flight + SpellDatabase.FrostFormDelay + 0.25f);
            Assert.AreEqual(1, Iceberg.All.Count);
            Iceberg ice = Iceberg.All[0];
            Assert.IsTrue(ice.Attackable, "满级被动下冰山应可被攻击");
            Assert.IsTrue(frostTarget2.IsFrozen);
            float expectedMul = _gm.Meta.SpellDamageMultiplier((int)SpellId.Frost) * (RuneRuntime.Instance != null ? RuneRuntime.Instance.OutgoingDamageMul() : 1f);   // 寒霜满级 1.54 × 符石倍率（未镶嵌时为 1）
            Assert.IsTrue(ice.TakeDamage(1000f), "攻击冰山应能提前打碎它");
            Assert.AreEqual(200f - SpellDatabase.IcebergBreakDamage * expectedMul, frostTarget2.Health.currentHp, 0.05f,
                "提前碎冰造成双倍伤害（52 × 当前伤害倍率）");
            Assert.IsFalse(frostTarget2.IsFrozen, "碎冰后应解除冰冻");

            // ---------- 磐岩：法术瓶落地生成岩土山、嘲讽射手攻击它 ----------
            _gm.Meta.spellLevels[(int)SpellId.Frost] = 1;   // 寒霜恢复 Lv1
            Enemy.DestroyAll();
            MovePlayerAway(28f);
            yield return null;
            Enemy.Spawn(EnemyKind.Shooter, new Vector2(36f, 0f));
            yield return null;
            caster = SelectSpell(SpellId.Rock);
            cursor = new Vector2(32f, 0.9f);
            ThrowSolver.Solution rockSol = level.ResolveThrow(PlayerController.Instance.ThrowOrigin, cursor, SpellDatabase.ThrowGravity);
            flight = rockSol.flightTime;
            Assert.IsTrue(rockSol.cursorOnArc, "磐岩准星应在抛物线上");
            Assert.IsTrue(caster.TryCast(cursor));
            Assert.AreEqual(1, SpellBottle.All.Count);
            yield return new WaitForSeconds(flight + 0.25f);
            Assert.AreEqual(0, SpellBottle.All.Count);
            Assert.AreEqual(1, RockWall.All.Count, "法术瓶落地后应生成岩土山");
            RockWall rock = RockWall.All[0];
            Assert.AreEqual(rockSol.landing.x, rock.Center.x, 0.01f, "岩土山应落在抛物线落点上");
            Assert.Greater(rock.Center.x, cursor.x, "落点应在准星右下方");
            Assert.AreEqual(SpellDatabase.RockHeight * 0.5f + 0.02f, rock.Center.y, 0.05f, "岩土山应落在平台顶面上");
            Assert.LessOrEqual(rock.Hp, SpellDatabase.RockHp + 0.01f);
            float rockHpAtSpawn = rock.Hp;
            Assert.Greater(rockHpAtSpawn, 0f, "岩土山生成时应有血量");
            yield return new WaitForSeconds(3.6f);
            Assert.Less(rock.Hp, rockHpAtSpawn, "被嘲讽的射手应攻击岩土山");

            // ---------- 磐岩满级被动：落地生成时击飞范围内敌人 ----------
            _gm.Meta.spellLevels[(int)SpellId.Rock] = MetaProgress.MaxWeaponLv;   // 只把磐岩升满级
            Enemy.DestroyAll();
            MovePlayerAway(36.5f);
            yield return null;
            Enemy knockTarget = Enemy.Spawn(EnemyKind.Shooter, new Vector2(42f, 0f));
            yield return null;
            caster = SelectSpell(SpellId.Rock);
            cursor = new Vector2(40f, 0.9f);
            rockSol = level.ResolveThrow(PlayerController.Instance.ThrowOrigin, cursor, SpellDatabase.ThrowGravity);
            flight = rockSol.flightTime;
            Assert.IsTrue(caster.TryCast(cursor));
            float maxY = 0f;
            float knockStart = Time.time;
            while (Time.time - knockStart < flight + 1.3f)
            {
                yield return null;
                if (knockTarget != null) maxY = Mathf.Max(maxY, knockTarget.Center.y);
            }
            Assert.Greater(maxY, 0.95f, "满级磐岩落地时应把范围内敌人击飞");

            // ---------- 毒药：法术瓶落地生成毒云，持续伤害 + 满级增伤 ----------
            Enemy.DestroyAll();
            MovePlayerAway(52f);
            yield return null;
            Enemy poisonTarget = Enemy.Spawn(EnemyKind.Shooter, new Vector2(56f, 0f));
            poisonTarget.Health.Init(200f);
            yield return null;
            caster = SelectSpell(SpellId.Poison);
            cursor = new Vector2(56f, 0.9f);
            ThrowSolver.Solution poisonSol = level.ResolveThrow(PlayerController.Instance.ThrowOrigin, cursor, SpellDatabase.ThrowGravity);
            flight = poisonSol.flightTime;
            Assert.IsTrue(poisonSol.cursorOnArc, "毒药准星应在抛物线上");
            Assert.IsTrue(caster.TryCast(cursor));
            yield return new WaitForSeconds(flight + 0.25f);
            Assert.AreEqual(0, SpellBottle.All.Count);
            Assert.AreEqual(1, PoisonCloud.All.Count, "法术瓶落地后应生成毒云");
            Assert.AreEqual(poisonSol.landing.x, PoisonCloud.All[0].Center.x, 0.01f, "毒云应生成在抛物线落点 x 上");
            Assert.Greater(poisonSol.landing.x, cursor.x);
            yield return new WaitForSeconds(1.5f);
            Assert.Less(poisonTarget.Health.currentHp, 190f, "毒云应持续造成伤害");
            Assert.IsTrue(poisonTarget.IsAlive, "200 血的射手不应在 2 秒内被毒死");
        }

        // ==================================================================
        // 13. 被冰冻的敌人：玩家贴近也不会被攻击
        // ==================================================================
        [UnityTest]
        public IEnumerator FrozenEnemy_DoesNotAttack_WhenPlayerIsClose()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;

            MovePlayerAway(10f);
            yield return null;
            Enemy rusher = Enemy.Spawn(EnemyKind.Rusher, new Vector2(10.6f, 0f));
            yield return null;

            rusher.ApplyFreeze(3f);
            yield return null;
            Transform ice = rusher.transform.Find("IceOverlay");
            Assert.IsNotNull(ice, "敌人应有冰冻覆盖层");
            Assert.IsTrue(ice.gameObject.activeSelf, "被冰冻时冰壳应显示");
            Assert.GreaterOrEqual(ice.childCount, 8, "冰壳应包含填充、亮边、反光与冰晶等元素");
            p.Health.Heal(100f);
            float hp0 = p.Health.currentHp;

            yield return new WaitForSeconds(1.2f);
            Assert.IsTrue(rusher.IsFrozen, "3 秒冰冻在 1.2 秒后应仍生效");
            Assert.AreEqual(hp0, p.Health.currentHp, 0.01f, "玩家靠近被冰冻的敌人不应被攻击（无接触伤害）");
        }

        // ==================================================================
        // 14. 远程敌人（射手）：主动贴近不会被攻击（不开火、无接触伤害）
        // ==================================================================
        [UnityTest]
        public IEnumerator Shooter_DoesNotAttack_WhenPlayerIsClose()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;

            MovePlayerAway(10f);
            yield return null;
            Enemy shooter = Enemy.Spawn(EnemyKind.Shooter, new Vector2(11.5f, 0f));
            yield return null;
            p.Health.Heal(100f);
            float hp0 = p.Health.currentHp;

            // 距离 1.5，处于近身盲区（ShooterDeadZone = 3.2）
            yield return new WaitForSeconds(2.2f);
            Assert.AreEqual(hp0, p.Health.currentHp, 0.01f, "贴近射手时不应被射击");

            // 贴到几乎重叠，也不应有接触伤害
            MovePlayerAway(11.6f);
            yield return null;
            yield return new WaitForSeconds(1.0f);
            Assert.AreEqual(hp0, p.Health.currentHp, 0.01f, "主动贴近远程敌人不应被接触伤害");

            // 退到远处后，射手应恢复正常开火
            MovePlayerAway(4f);
            yield return null;
            float t0 = Time.time;
            while (p.Health.currentHp >= hp0 - 0.001f && Time.time - t0 < 4f)
            {
                yield return null;
            }
            Assert.Less(p.Health.currentHp, hp0, "离开近身盲区后射手应恢复攻击");
        }

        // ==================================================================
        // 15. 21 关可逐关进入并生成对应类型（抽样：每章推进 / 防守 / 首领各一关）
        // ==================================================================
        [UnityTest]
        public IEnumerator AllLevelKinds_Load_From_LevelSelect()
        {
            yield return Boot();
            int[] samples =
            {
                LevelDatabase.IndexOf(0, 1),   // 1-2 推进
                LevelDatabase.IndexOf(1, 3),   // 2-4 防守
                LevelDatabase.IndexOf(2, 6)    // 3-7 首领
            };
            for (int i = 0; i < samples.Length; i++)
            {
                int idx = samples[i];
                Assert.IsTrue(_gm.CanStartLevel(idx), "21 关应可直接选择进入：" + idx);
                _gm.StartLevel(idx);
                yield return null;
                Assert.AreEqual(GameState.Playing, _gm.State);
                Assert.AreEqual(LevelDatabase.Levels[idx].type, _gm.Level.Def.type);
                Assert.IsNotNull(PlayerController.Instance);
                if (LevelDatabase.Levels[idx].type == LevelType.Climb)
                    Assert.IsNotNull(Enemy.Boss, "首领关应生成 Boss");
                _gm.EnterHub();
                yield return null;
            }
        }

        // ==================================================================
        // 16. 跳跃高度：比初版提升约 20%，能覆盖所有常规平台层差
        // ==================================================================
        [UnityTest]
        public IEnumerator JumpHeight_ReachesAllPlatformTiers()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;

            float g = p.gravityScale * 9.81f;
            float jumpHeight = p.jumpSpeed * p.jumpSpeed / (2f * g);

            // 初版 12.5 时约 2.49 格；+20% 后约 3.03 格
            Assert.Greater(jumpHeight, 2.92f, "跳跃高度应比初版（约 2.49 格）高约 20%，实际 " + jumpHeight.ToString("0.00"));
            Assert.Greater(jumpHeight - 0.25f, 2.4f, "应留有 0.25 格余量跳上 2.4 格薄平台");

            // 全部 21 关：薄平台不超过 2.4 格；攀爬关层差 2.1 格；可破坏高台都能从薄平台再跳一层（落差 ≤ 2.2）
            for (int i = 0; i < LevelDatabase.Levels.Length; i++)
            {
                LevelDef def = LevelDatabase.Levels[i];
                for (int k = 0; k < def.platforms.Count; k++)
                {
                    PlatformSpec pl = def.platforms[k];
                    if (!pl.oneWay && !pl.breakable) continue;   // 薄平台 / 可破坏高台
                    float top = pl.y + pl.height * 0.5f;
                    Assert.LessOrEqual(top, 4.6f, "第 " + i + " 关存在过高的平台：" + top);
                }
            }
        }

        // ==================================================================
        // 17. 主界面、竞速选关与竞速通关记录
        // ==================================================================
        [UnityTest]
        public IEnumerator MainMenu_RaceSelect_And_RaceRecord_Flow()
        {
            yield return Boot();     // ResetSave 后处于营地

            _gm.EnterMainMenu();
            yield return null;
            Assert.AreEqual(GameState.MainMenu, _gm.State);
            Assert.IsNull(PlayerController.Instance, "主界面不应有玩家");

            _gm.OpenRaceSelect();
            yield return null;
            Assert.AreEqual(GameState.RaceSelect, _gm.State);

            int raceIdx = LevelDatabase.IndexOf(0, 1);   // 1-2 推进型
            _gm.StartRace(raceIdx);
            yield return null;
            Assert.AreEqual(GameState.Playing, _gm.State);
            Assert.AreEqual(GameMode.Race, _gm.Mode);
            Assert.AreEqual(raceIdx, _gm.CurrentLevelIndex);
            Assert.AreEqual(LevelDatabase.Levels[raceIdx].type, _gm.Level.Def.type);
            Assert.AreEqual(0, Object.FindObjectsOfType<Pickup>().Length, "竞速模式不应生成掉落物（初始也无）");

            // 击杀一个敌人：竞速也计入击杀数，但不产生地上掉落物
            Enemy extra = Enemy.Spawn(EnemyKind.Rusher, new Vector2(6f, 0f));
            yield return null;
            extra.TakeDamage(9999f, DamageSource.Spell, 0f);
            yield return null;
            Assert.AreEqual(1, _gm.RunKills);
            Assert.Greater(_gm.RunScore, 0);

            // 传送到终点 → 通关并记录用时
            PlayerController.Instance.transform.position = new Vector3(LevelDatabase.Levels[raceIdx].finishX + 1f, 1.2f, 0f);
            yield return null;
            yield return null;
            Assert.AreEqual(GameState.Result, _gm.State);
            Assert.IsTrue(_gm.LastResultWon);
            Assert.AreEqual(GameMode.Race, _gm.Mode);
            Assert.IsTrue(_gm.ChallengeNewRecord, "第一次通关应刷新竞速纪录");
            Assert.Greater(_gm.Meta.GetBestRaceTime(raceIdx), 0f);
            Assert.Greater(_gm.RunTime, 0f);

            // 挑战模式的「再来一次」应重新开始同一竞速关
            _gm.RetryLevel();
            yield return null;
            Assert.AreEqual(GameState.Playing, _gm.State);
            Assert.AreEqual(GameMode.Race, _gm.Mode);
            Assert.AreEqual(raceIdx, _gm.CurrentLevelIndex);

            _gm.EnterHub();
            yield return null;
            Assert.AreEqual(GameState.Hub, _gm.State);
            Assert.AreEqual(GameMode.Campaign, _gm.Mode);
        }

        // ==================================================================
        // 18. 高分挑战：限时 5 分钟、持续刷怪、击杀得分并记录最高分
        // ==================================================================
        [UnityTest]
        public IEnumerator HighScore_Challenge_Spawns_Scores_And_Records()
        {
            yield return Boot();
            _gm.StartHighScore();
            yield return null;

            Assert.AreEqual(GameState.Playing, _gm.State);
            Assert.AreEqual(GameMode.HighScore, _gm.Mode);
            Assert.AreEqual(-1, _gm.CurrentLevelIndex);
            Assert.AreEqual(300f, _gm.Level.Def.defendDuration, 0.01f, "高分挑战限时 5 分钟");
            Assert.AreEqual(0, Enemy.All.Count, "开局不预置敌人");

            // 刚进关卡不动：不出怪、不计时
            yield return new WaitForSeconds(0.4f);
            Assert.AreEqual(0, Enemy.All.Count, "没往右走之前不应出怪");
            Assert.AreEqual(0f, _gm.Level.SurviveTimer, 0.001f);

            // 向右走出一段距离 → 解锁出怪
            MovePlayerAway(_gm.Level.Def.playerStart.x + LevelManager.SpawnUnlockDistance + 0.3f);
            yield return null;
            Assert.IsTrue(_gm.Level.SpawnsUnlocked);

            // 等刷怪器刷出第一批敌人
            float t0 = Time.time;
            while (Enemy.All.Count == 0 && Time.time - t0 < 4f)
            {
                PlayerController.Instance.Health.Heal(100f);
                yield return null;
            }
            Assert.Greater(Enemy.All.Count, 0, "高分挑战应持续刷怪");

            // 击杀一只：按种类加分、击杀数 +1
            Enemy victim = Enemy.All[0];
            int expected = GameManager.EnemyScore(victim);
            int killsBefore = _gm.RunKills;
            int scoreBefore = _gm.RunScore;
            victim.TakeDamage(9999f, DamageSource.Spell, 0f);
            yield return null;
            Assert.AreEqual(killsBefore + 1, _gm.RunKills);
            Assert.AreEqual(scoreBefore + expected, _gm.RunScore, "击杀得分应按敌人种类累加");

            // 把计时推到接近 300 秒：应在时间到后结算为完成
            SetPrivateField(_gm.Level, "_surviveTimer", 299.85f);
            float wait = Time.time;
            while (_gm.State == GameState.Playing && Time.time - wait < 2f)
            {
                PlayerController.Instance.Health.Heal(100f);
                yield return null;
            }
            Assert.AreEqual(GameState.Result, _gm.State, "高分挑战时间到应进入结算");
            Assert.IsTrue(_gm.LastResultWon);
            Assert.AreEqual(GameMode.HighScore, _gm.Mode);
            Assert.AreEqual(_gm.RunScore, _gm.Meta.bestHighScore, "首次挑战最高分应等于本局得分");
            Assert.IsTrue(_gm.ChallengeNewRecord);
        }

        // ==================================================================
        // 19. 生存模式：波次递增、难度成长，死亡时记录最久时间与波次
        // ==================================================================
        [UnityTest]
        public IEnumerator Survival_Challenge_Spawns_Waves_And_Records_On_Death()
        {
            yield return Boot();
            _gm.StartSurvival();
            yield return null;

            Assert.AreEqual(GameState.Playing, _gm.State);
            Assert.AreEqual(GameMode.Survival, _gm.Mode);
            Assert.AreEqual(1, _gm.Level.SurvivalWave);

            // 刚进关卡不动：不出怪、不计时
            yield return new WaitForSeconds(0.4f);
            Assert.AreEqual(0, Enemy.All.Count, "没往右走之前不应出怪");
            Assert.AreEqual(0f, _gm.Level.SurviveTimer, 0.001f);

            // 向右走出一段距离 → 解锁出怪
            MovePlayerAway(_gm.Level.Def.playerStart.x + LevelManager.SpawnUnlockDistance + 0.3f);
            yield return null;
            Assert.IsTrue(_gm.Level.SpawnsUnlocked);

            float t0 = Time.time;
            while (Enemy.All.Count == 0 && Time.time - t0 < 4f)
            {
                PlayerController.Instance.Health.Heal(100f);
                yield return null;
            }
            Assert.Greater(Enemy.All.Count, 0, "生存模式应持续刷怪");

            // 把计时推到第 3 波：波次与难度倍率应同步成长
            SetPrivateField(_gm.Level, "_surviveTimer", 31f);
            yield return null;
            Assert.AreEqual(3, _gm.Level.SurvivalWave, "31 秒应处于第 3 波（每 15 秒一波）");
            Assert.Greater(_gm.Level.RuntimeEnemyHpMul, 1.2f, "波次越高敌人血量倍率越高");
            Assert.Greater(_gm.Level.RuntimeEnemyDmgMul, 1.1f, "波次越高敌人伤害倍率越高");

            // 让角色死亡（掉出屏幕 / 常规死亡都走同一套结算）
            PlayerController.Instance.Health.Kill();
            yield return null;
            yield return null;

            Assert.AreEqual(GameState.Result, _gm.State);
            Assert.IsFalse(_gm.LastResultWon);
            Assert.AreEqual(GameMode.Survival, _gm.Mode);
            Assert.Greater(_gm.Meta.bestSurvivalTime, 30f, "生存记录应保存坚持时间");
            Assert.AreEqual(3, _gm.Meta.bestSurvivalWave, "应记录到达的最高波次");
            Assert.IsTrue(_gm.ChallengeNewRecord);
            Assert.IsTrue(_gm.ChallengeRecordText.Contains("坚持"), "结算文案应包含坚持时间");
        }

        // ==================================================================
        // 20. 投掷瞄准旧方案可作为选项切换（默认仍为穿过准星方案）
        // ==================================================================
        [UnityTest]
        public IEnumerator ThrowAim_Legacy_Option_Works_And_Default_Is_ThroughCursor()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            LevelManager level = _gm.Level;
            PlayerController pc = PlayerController.Instance;
            WeaponDef bomb = WeaponDatabase.Guns[3];
            float g = 9.81f * bomb.gravityScale;
            Vector2 cursor = new Vector2(17f, 1.8f);   // 避开 12 号薄平台正下方，落点在地面

            // 默认：穿过准星方案
            Assert.AreEqual(ThrowAimMode.ThroughCursor, ThrowSolver.AimMode);
            ThrowSolver.Solution throughSol = level.ResolveThrow(pc.ThrowOrigin, cursor, g);
            Assert.IsTrue(throughSol.cursorOnArc, "默认方案准星应在抛物线上");
            Assert.Greater(throughSol.landing.x, cursor.x, "默认方案落点在准星右下方（随轨迹延伸）");

            // 切换到初版方案：落点 = 准星正下方平台上的点（x 对齐准星）
            ThrowSolver.AimMode = ThrowAimMode.LegacyNearestPlatform;
            ThrowSolver.Solution legacySol = level.ResolveThrow(pc.ThrowOrigin, cursor, g);
            Assert.IsTrue(legacySol.onGround);
            Assert.AreEqual(17f, legacySol.landing.x, 0.01f, "初版方案落点 x 对齐准星");
            Assert.AreEqual(0f, legacySol.landing.y, 0.01f, "初版方案落点在准星下方平台顶面");
            Assert.IsFalse(legacySol.cursorOnArc, "初版方案下准星通常不在抛物线上（落点被吸附到平台）");
            Vector2 atLanding = ThrowSolver.PositionAt(legacySol.origin, legacySol.velocity, legacySol.gravity, legacySol.flightTime);
            Assert.AreEqual(legacySol.landing.x, atLanding.x, 0.002f);
            Assert.AreEqual(legacySol.landing.y, atLanding.y, 0.002f);

            // 预览也使用选中的方案
            AimGuide guide = AimGuide.Instance;
            PlayerShooter shooter = PlayerShooter.Instance;
            SelectWeapon(3);
            guide.ComputePreview(cursor);
            Assert.IsTrue(guide.Visible && guide.IsThrow);
            Assert.AreEqual(17f, guide.Landing.x, 0.01f);
            Assert.AreEqual(0f, guide.Landing.y, 0.01f);
            Assert.IsFalse(guide.CursorOnArc);

            // 切回默认，恢复穿过准星方案
            ThrowSolver.AimMode = ThrowAimMode.ThroughCursor;
            guide.ComputePreview(cursor);
            Assert.IsTrue(guide.CursorOnArc);
            Assert.Greater(guide.Landing.x, cursor.x);
        }

        // ==================================================================
        // 21. 近战敌人碰到玩家不会立刻造成伤害：先前摇，命中后进入攻击间隔
        // ==================================================================
        [UnityTest]
        public IEnumerator MeleeEnemy_HasWindup_ThenAttackInterval()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;

            MovePlayerAway(10f);
            yield return null;
            Enemy rusher = Enemy.Spawn(EnemyKind.Rusher, new Vector2(10.6f, 0f));
            yield return null;   // 一帧后冲锋兵已贴到玩家身上

            p.Health.Heal(100f);
            float hp0 = p.Health.currentHp;

            // 首次抬手时间有 0.05~0.35 秒的小幅随机延迟：等待前摇开始
            float waitWindup = Time.time;
            while (!rusher.IsMeleeWindingUp && Time.time - waitWindup < 0.5f) yield return null;
            Assert.IsTrue(rusher.IsMeleeWindingUp, "贴身瞬间应进入前摇而不是直接造成伤害");
            Assert.AreEqual(hp0, p.Health.currentHp, 0.01f, "接触瞬间不应立刻掉血");

            // 前摇（0.38 秒）尚未结束时：仍不应掉血
            yield return new WaitForSeconds(0.25f);
            Assert.IsTrue(rusher.IsMeleeWindingUp, "0.25 秒时应仍处于前摇中");
            Assert.AreEqual(hp0, p.Health.currentHp, 0.01f, "前摇期间不应造成伤害");

            // 前摇结束后：在攻击范围内才结算一次伤害（冲锋兵 18 点 × 1-1 伤害倍率 0.85 = 15.3）
            yield return new WaitForSeconds(0.25f);
            Assert.IsFalse(rusher.IsMeleeWindingUp, "前摇结束后应退出前摇");
            float rusherDmg = Enemy.RusherTouchDamage * LevelDatabase.Levels[0].enemyDmgMul;
            Assert.AreEqual(hp0 - rusherDmg, p.Health.currentHp, 0.01f, "前摇结束后应造成一次 18 × 0.85 = 15.3 点伤害");
            Assert.Greater(rusher.MeleeCooldown, 0f, "命中后应进入攻击间隔");
            float hp1 = p.Health.currentHp;

            // 攻击间隔（0.75 秒）内继续贴身：不应连续掉血
            yield return new WaitForSeconds(0.5f);
            Assert.AreEqual(hp1, p.Health.currentHp, 0.01f, "攻击间隔内贴身不应再次掉血");

            // 间隔结束后重新起手：先前摇再出第二下
            yield return new WaitForSeconds(0.85f);
            Assert.AreEqual(hp1 - rusherDmg, p.Health.currentHp, 0.01f, "攻击间隔结束后应重新前摇并打出第二次伤害");

            // 盾兵前摇更长，且同样不会接触即伤
            Enemy.DestroyAll();
            yield return new WaitForSeconds(1.0f);   // 等玩家受击无敌帧（0.6 秒）结束
            MovePlayerAway(14f);
            yield return null;
            Enemy shield = Enemy.Spawn(EnemyKind.Shield, new Vector2(14.6f, 0f));
            yield return null;
            p.Health.Heal(100f);
            float hpS = p.Health.currentHp;
            float waitWS = Time.time;
            while (!shield.IsMeleeWindingUp && Time.time - waitWS < 0.5f) yield return null;
            Assert.IsTrue(shield.IsMeleeWindingUp, "盾兵贴身应进入前摇");
            yield return new WaitForSeconds(0.3f);
            Assert.AreEqual(hpS, p.Health.currentHp, 0.01f, "盾兵前摇（0.5 秒）期间不应造成伤害");
            yield return new WaitForSeconds(0.35f);
            Assert.AreEqual(hpS - Enemy.ShieldTouchDamage * LevelDatabase.Levels[0].enemyDmgMul, p.Health.currentHp, 0.01f, "盾兵前摇结束后造成一次 20 × 0.85 = 17 点伤害");
        }

        // ==================================================================
        // 22. 近战前摇可被打断：后撤躲开 / 冰冻，都不会掉血
        // ==================================================================
        [UnityTest]
        public IEnumerator MeleeWindup_Interrupted_ByDodge_OrFreeze()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;

            // ---- 后撤躲开前摇 ----
            MovePlayerAway(10f);
            yield return null;
            Enemy rusher = Enemy.Spawn(EnemyKind.Rusher, new Vector2(10.6f, 0f));
            yield return null;
            p.Health.Heal(100f);
            float hp0 = p.Health.currentHp;
            float waitW1 = Time.time;
            while (!rusher.IsMeleeWindingUp && Time.time - waitW1 < 0.5f) yield return null;
            Assert.IsTrue(rusher.IsMeleeWindingUp);

            MovePlayerAway(14f);   // 前摇中途后撤出攻击范围
            yield return new WaitForSeconds(0.6f);
            Assert.AreEqual(hp0, p.Health.currentHp, 0.01f, "前摇期间后撤出范围应能躲开伤害");

            // ---- 冰冻打断前摇 ----
            Enemy.DestroyAll();
            yield return null;
            MovePlayerAway(10f);
            yield return null;
            Enemy rusher2 = Enemy.Spawn(EnemyKind.Rusher, new Vector2(10.6f, 0f));
            yield return null;
            p.Health.Heal(100f);
            float hp1 = p.Health.currentHp;
            float waitW2 = Time.time;
            while (!rusher2.IsMeleeWindingUp && Time.time - waitW2 < 0.5f) yield return null;
            Assert.IsTrue(rusher2.IsMeleeWindingUp);

            rusher2.ApplyFreeze(1.5f);
            yield return null;
            Assert.IsFalse(rusher2.IsMeleeWindingUp, "冰冻应立刻打断前摇");
            yield return new WaitForSeconds(0.8f);
            Assert.AreEqual(hp1, p.Health.currentHp, 0.01f, "前摇被冰冻打断后不应造成伤害");
        }

        // ==================================================================
        // 23. 出怪方向：v5.5 章节防守关（1-4 等）从玩家左右两侧出场；生存 / 高分挑战仍只从右侧进入
        // ==================================================================
        [UnityTest]
        public IEnumerator WaveSpawns_DefendBothSides_ChallengesRightOnly()
        {
            yield return Boot();

            // 防守关 1-4：从左右两侧屏幕外入场
            yield return AssertSpawnSides(() => _gm.StartLevel(LevelDatabase.IndexOf(0, 3)), 8f, 4, true);

            // 生存挑战：仍只从右侧
            _gm.EnterHub();
            yield return null;
            yield return AssertSpawnSides(() => _gm.StartSurvival(), 4f, 1, false);

            // 高分挑战：仍只从右侧
            _gm.EnterHub();
            yield return null;
            yield return AssertSpawnSides(() => _gm.StartHighScore(), 4f, 2, false);
        }

        private IEnumerator AssertSpawnSides(System.Action start, float duration, int minEnemies, bool expectBothSides)
        {
            start();
            yield return null;

            // 刚进关卡、原地不动：不应出怪
            yield return new WaitForSeconds(0.4f);
            Assert.AreEqual(0, Enemy.All.Count, "刚进关卡、没往右走之前不应出怪");
            Assert.AreEqual(0, _gm.Level.SpawnedTotal);
            Assert.IsFalse(_gm.Level.SpawnsUnlocked);

            // 向右走出一段距离 → 解锁出怪
            MovePlayerAway(_gm.Level.Def.playerStart.x + LevelManager.SpawnUnlockDistance + 0.3f);
            yield return null;
            Assert.IsTrue(_gm.Level.SpawnsUnlocked, "向右走出一段距离后应解锁出怪");

            float width = _gm.Level.Def.width;
            HashSet<Enemy> seen = new HashSet<Enemy>();
            float minSpawnX = float.MaxValue, maxSpawnX = float.MinValue;
            int edgeSeen = 0;
            float elapsed = 0f;
            float killTick = 0f;
            while (elapsed < duration)
            {
                PlayerController p = PlayerController.Instance;
                if (p != null && p.Health != null) p.Health.Heal(100f);
                for (int i = 0; i < Enemy.All.Count; i++)
                {
                    Enemy e = Enemy.All[i];
                    if (e != null && seen.Add(e) && !e.IsFlyer && !e.IsBomber && e.Entry == SpawnEntry.Edge)
                    {
                        minSpawnX = Mathf.Min(minSpawnX, e.transform.position.x);
                        maxSpawnX = Mathf.Max(maxSpawnX, e.transform.position.x);
                        edgeSeen++;
                    }
                }
                // 定期清场模拟击杀，让刷怪器持续出怪（同屏上限不会被填满停刷）
                killTick += Time.deltaTime;
                if (killTick >= 0.7f)
                {
                    killTick = 0f;
                    Enemy.DestroyAll();
                }
                elapsed += Time.deltaTime;
                yield return null;
            }

            Assert.GreaterOrEqual(seen.Count, minEnemies, "应刷出至少 " + minEnemies + " 只敌人");
            if (expectBothSides)
            {
                Assert.GreaterOrEqual(edgeSeen, 2, "章节防守关应观察到至少 2 只从边缘地面走入（Edge）的敌人");
                Assert.Less(minSpawnX, 2.0f, "防守关应有敌人从左侧边缘出现（实际最靠左 Edge 出生点 x = " + minSpawnX.ToString("0.00") + "）");
                Assert.Greater(maxSpawnX, width - 2.0f, "防守关应有敌人从右侧边缘出现（实际最靠右 Edge 出生点 x = " + maxSpawnX.ToString("0.00") + "）");
            }
            else if (edgeSeen > 0)
            {
                // 平台跳下 / 破土钻出的敌人允许在场地内分散；只校验从右侧地面走入（Edge）的敌人刷在右半场
                Assert.Greater(minSpawnX, width * 0.5f,
                    "挑战模式从右侧地面走入的敌人应刷在场地右半（实际最靠左 Edge 出生点 x = " + minSpawnX.ToString("0.00") + "）");
            }
        }

        // ==================================================================
        // 24. 寻路：行走敌人能跳过地面上的深渊（不会卡在边缘或掉下去）
        // ==================================================================
        [UnityTest]
        public IEnumerator Walkers_Cross_DeepGap_InsteadOf_StuckOrFalling()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;

            // 第一关地面：[0,22] | 缺口 3.5 | [25.5,46] | 缺口 3.5 | [49.5,74]
            // 玩家站在第二段地面上，冲锋兵与盾兵在缺口左侧：必须自己跳过深渊追过来
            MovePlayerAway(35f);
            yield return null;
            Enemy rusher = Enemy.Spawn(EnemyKind.Rusher, new Vector2(18f, 0f));
            Enemy shield = Enemy.Spawn(EnemyKind.Shield, new Vector2(15f, 0f));
            yield return null;

            float t0 = Time.time;
            bool rusherCrossed = false, shieldCrossed = false;
            while (Time.time - t0 < 9f && !(rusherCrossed && shieldCrossed))
            {
                p.Health.Heal(100f);
                if (rusher != null && rusher.IsAlive && rusher.transform.position.x > 26.2f && rusher.transform.position.y > -0.2f) rusherCrossed = true;
                if (shield != null && shield.IsAlive && shield.transform.position.x > 26.2f && shield.transform.position.y > -0.2f) shieldCrossed = true;
                yield return null;
            }

            Assert.IsTrue(rusher != null && rusher.IsAlive, "冲锋兵不应掉进深渊");
            Assert.IsTrue(rusherCrossed, "冲锋兵应跳过 3.5 格深渊（实际 x=" + (rusher != null ? rusher.transform.position.x : -99f).ToString("0.00") + "）");
            Assert.IsTrue(shield != null && shield.IsAlive, "盾兵不应掉进深渊");
            Assert.IsTrue(shieldCrossed, "盾兵应跳过 3.5 格深渊（实际 x=" + (shield != null ? shield.transform.position.x : -99f).ToString("0.00") + "）");

            // 玩家在深渊另一侧很远时也会跨过缺口（不再要求玩家在 5 格内才起跳）
            Assert.Greater(rusher.transform.position.x, 30f, "冲锋兵跨过缺口后应继续追到玩家附近");
        }

        // ==================================================================
        // 25. 寻路：行走敌人能跳上平台追玩家
        // ==================================================================
        // 25. 寻路（v4.8）：近战怪不再跳上单向平台；玩家站在薄平台上时，
        //     冲锋兵在平台下方蓄力「跳扑」（有前摇，可躲避 / 取消），盾兵只在下方等待
        // ==================================================================
        [UnityTest]
        public IEnumerator Walkers_DoNotClimbPlatforms_LeapAttackFromBelow()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;

            // 第一关薄平台：中心 12、顶面 2.4、宽 5（[9.5, 14.5]）
            MovePlayerAway(12f);
            p.transform.position = new Vector3(12f, 2.4f + PlayerController.Height * 0.5f + 0.03f, 0f);
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();
            if (prb != null) prb.SetVelocity(Vector2.zero);
            yield return new WaitForSeconds(0.3f);
            Assert.IsTrue(p.IsGrounded, "玩家应站在薄平台上");
            Assert.AreEqual(1, p.HighGroundTier, "薄平台 = 高地档位 1");

            Enemy rusher = Enemy.Spawn(EnemyKind.Rusher, new Vector2(8f, 0f));
            Enemy shield = Enemy.Spawn(EnemyKind.Shield, new Vector2(6f, 0f));
            yield return null;

            // 观察 5 秒：两者都不能跳上薄平台；冲锋兵应出现跳扑前摇 / 腾空，盾兵只在下方等待
            float t0 = Time.time;
            float rusherAboveTime = 0f, rusherMaxAbove = 0f;
            bool shieldOnPlatform = false, leapWindupSeen = false, leapAirSeen = false;
            while (Time.time - t0 < 5f)
            {
                p.Health.Heal(100f);
                if (rusher != null && rusher.IsAlive)
                {
                    if (rusher.transform.position.y > 2.3f) { rusherAboveTime += Time.deltaTime; rusherMaxAbove = Mathf.Max(rusherMaxAbove, rusherAboveTime); }
                    else rusherAboveTime = 0f;
                    if (rusher.IsLeapWindingUp) leapWindupSeen = true;
                    if (rusher.IsLeapAttacking) leapAirSeen = true;
                }
                if (shield != null && shield.IsAlive && shield.transform.position.y > 2.3f) shieldOnPlatform = true;
                yield return null;
            }
            Assert.Less(rusherMaxAbove, 0.6f, "冲锋兵跳扑不会越过平台顶面，不会落上单向薄平台（平台是近战临时安全区）");
            Assert.Less(rusher.transform.position.y, 2.3f, "跳扑结束后冲锋兵应回到地面");
            Assert.IsFalse(shieldOnPlatform, "盾兵不应跳上单向薄平台");
            Assert.IsTrue(leapWindupSeen, "冲锋兵在平台下方应蓄力跳扑（带前摇提示）");
            Assert.IsTrue(leapAirSeen, "冲锋兵应跃起跳扑玩家");

            // ---- 跳扑前摇期间玩家离开：跳扑应取消（不进入腾空扑击） ----
            Enemy.DestroyAll();
            yield return null;
            p.transform.position = new Vector3(12f, 2.4f + PlayerController.Height * 0.5f + 0.03f, 0f);
            if (prb != null) prb.SetVelocity(Vector2.zero);
            yield return new WaitForSeconds(0.25f);
            Enemy dodger = Enemy.Spawn(EnemyKind.Rusher, new Vector2(12f, 0f));
            float tWind = Time.time;
            while (!dodger.IsLeapWindingUp && Time.time - tWind < 3f) { p.Health.Heal(100f); yield return null; }
            Assert.IsTrue(dodger.IsLeapWindingUp, "贴近后应进入跳扑前摇");
            // 蓄力期间侧移离开（水平距离 3.5 格 > 跳扑触发范围 2.2 格）
            p.transform.position = new Vector3(15.5f, 2.4f + PlayerController.Height * 0.5f + 0.03f, 0f);
            if (prb != null) prb.SetVelocity(Vector2.zero);
            bool attackedAfterDodge = false;
            float tDodge = Time.time;
            while (Time.time - tDodge < 0.9f)
            {
                p.Health.Heal(100f);
                if (dodger != null && dodger.IsLeapAttacking) attackedAfterDodge = true;
                yield return null;
            }
            Assert.IsFalse(attackedAfterDodge, "蓄力期间玩家离开跳扑范围，跳扑应取消");
            Assert.AreEqual(100f, p.Health.currentHp, 0.5f, "躲开后玩家不应掉血");

            // ---- 原地不动：跳扑命中玩家一次 ----
            Enemy.DestroyAll();
            yield return null;
            p.transform.position = new Vector3(12f, 2.4f + PlayerController.Height * 0.5f + 0.03f, 0f);
            if (prb != null) prb.SetVelocity(Vector2.zero);
            yield return new WaitForSeconds(0.25f);
            p.Health.Init(100f);
            Enemy attacker = Enemy.Spawn(EnemyKind.Rusher, new Vector2(12f, 0f));
            float tHit = Time.time;
            float hp0 = p.Health.currentHp;
            while (p.Health.currentHp >= hp0 - 0.01f && Time.time - tHit < 4f) yield return null;
            Assert.Less(p.Health.currentHp, hp0 - 0.01f, "原地不动应被跳扑命中");
            Assert.IsFalse(attacker == null || !attacker.IsAlive, "跳扑命中后冲锋兵应存活落地");

            // ---- 可破坏高台（顶面 4.4）超出跳扑高度：近战怪只能走到正下方等待 ----
            Enemy.DestroyAll();
            yield return null;
            p.Health.Init(100f);
            p.transform.position = new Vector3(18.5f, 4.4f + PlayerController.Height * 0.5f + 0.03f, 0f);
            if (prb != null) prb.SetVelocity(Vector2.zero);
            yield return new WaitForSeconds(0.3f);
            Assert.IsTrue(p.IsGrounded, "玩家应站在高台上");
            Assert.AreEqual(2, p.HighGroundTier, "可破坏高台 = 高地档位 2");
            Enemy climber = Enemy.Spawn(EnemyKind.Rusher, new Vector2(15f, 0f));
            yield return null;
            float t1 = Time.time;
            bool climberUp = false, climberLeap = false;
            while (Time.time - t1 < 3f)
            {
                p.Health.Heal(100f);
                if (climber != null && climber.IsAlive)
                {
                    if (climber.transform.position.y > 3.8f) climberUp = true;
                    if (climber.IsLeapWindingUp || climber.IsLeapAttacking) climberLeap = true;
                }
                yield return null;
            }
            Assert.IsFalse(climberUp, "冲锋兵不应跳上可破坏高台");
            Assert.IsFalse(climberLeap, "可破坏高台超出跳扑高度，不应起跳");
        }

        // ==================================================================
        // 26. 推进关：刚进关卡不出怪；走进战区后锁镜头、从屏幕右侧外分波进场，清空后放行
        // ==================================================================
        [UnityTest]
        public IEnumerator AdvanceLevel_Enemies_Enter_From_Right_As_Player_Advances()
        {
            yield return Boot();
            _gm.StartLevel(0);
            yield return null;
            PlayerController p = PlayerController.Instance;

            Assert.AreEqual(0, Enemy.All.Count, "刚进关卡时场上不应有敌人");
            yield return new WaitForSeconds(0.5f);
            Assert.AreEqual(0, Enemy.All.Count, "玩家没往右走之前不应出怪");
            Assert.AreEqual(0, _gm.Level.SpawnedTotal);
            Assert.IsFalse(_gm.Level.SpawnsUnlocked);

            HashSet<Enemy> seen = new HashSet<Enemy>();
            float minSpawnOffset = float.MaxValue;
            int nonEdgeEntries = 0;

            // 走进第一个战区（x ≥ 出生点 + 3）：触发遭遇战，镜头锁到战区右边界，整波排队后错开出场
            MovePlayerAway(LevelDatabase.Levels[0].playerStart.x + LevelManager.SpawnUnlockDistance + 0.4f);
            yield return null;
            Assert.IsTrue(_gm.Level.EncounterActive, "走进战区应触发遭遇战");
            Assert.IsTrue(_gm.Level.SpawnsUnlocked, "往右走一段距离后应解锁出怪");
            float lockX = _gm.Level.EncounterLockX;
            Assert.Greater(lockX, LevelDatabase.Levels[0].playerStart.x + 10f, "战区应有足够的战斗空间");

            // 模拟玩家清怪：每帧记录新出现的敌人，清场后下一波会继续刷出；两波清空后战区放行
            float deadline = Time.time + 15f;
            while (Time.time < deadline && (_gm.Level.EncounterActive || Enemy.All.Count > 0))
            {
                p.Health.Heal(100f);
                Camera cam = Camera.main;
                float camRight = cam.transform.position.x + cam.orthographicSize * cam.aspect;
                for (int i = 0; i < Enemy.All.Count; i++)
                {
                    Enemy e = Enemy.All[i];
                    if (e != null && seen.Add(e) && !e.IsFlyer && !e.IsBomber)
                    {
                        // v5.0：只有从右侧地面走入（Edge）的敌人才要求在镜头右缘外；
                        // 平台顶跳下 / 破土钻出的敌人会在场景内分散入场
                        if (e.Entry == SpawnEntry.Edge)
                            minSpawnOffset = Mathf.Min(minSpawnOffset, e.transform.position.x - camRight);
                        else
                            nonEdgeEntries++;
                    }
                }
                if (Enemy.All.Count > 0)
                {
                    Enemy.DestroyAll();
                    yield return null;
                }
                yield return new WaitForSeconds(0.08f);
            }

            Assert.IsFalse(_gm.Level.EncounterActive, "清空战区全部波次后应放行");
            Assert.Greater(seen.Count, 8, "一路往右推进应陆续有敌人出场（实际 " + seen.Count + " 只，已生成 " + _gm.Level.SpawnedTotal + "）");
            Assert.Greater(minSpawnOffset, 0.1f, "从右侧地面走入（Edge）的敌人都应出现在镜头右边缘（屏幕右侧）之外，实际最小偏移 " + minSpawnOffset.ToString("0.00"));
            Assert.Greater(nonEdgeEntries, 0, "应出现从平台跳下 / 破土钻出的入场方式（不再全部挤在右侧地面）");
        }

        // ==================================================================
        // 27. 首领关：横向展开的竞技场，地面全覆盖并延伸到关卡边界外，不预置小怪
        // ==================================================================
        [Test]
        public void ClimbLevels_FullCoverage_NoFallEdges()
        {
            for (int ch = 0; ch < LevelDatabase.ChapterCount; ch++)
            {
                LevelDef def = LevelDatabase.Levels[LevelDatabase.IndexOf(ch, 6)];
                Assert.AreEqual(LevelType.Climb, def.type);
                Assert.GreaterOrEqual(def.width, 40f, "首领关应横向展开（宽度接近推进关）");
                Assert.AreEqual(0, def.spawns.Count, "首领关不预置小怪，只由首领召唤");
                Assert.AreEqual(0f, def.bossFeetY, 0.01f, "首领站在最下层地面上");
                Assert.Greater(def.bossX, def.width * 0.6f, "首领位于场地右侧");

                bool hasGround = false;
                foreach (PlatformSpec p in def.platforms)
                {
                    float left = p.x - p.width * 0.5f;
                    float right = p.x + p.width * 0.5f;
                    float top = p.y + p.height * 0.5f;

                    if (!p.oneWay && !p.breakable && p.height > 5f)
                    {
                        hasGround = true;
                        Assert.LessOrEqual(left, -2f, "首领关最下层地面应向关卡左边界外延伸，不能留有会掉出去的地面边缘");
                        Assert.GreaterOrEqual(right, def.width + 2f, "首领关最下层地面应向关卡右边界外延伸，不能留有会掉出去的地面边缘");
                    }
                    else
                    {
                        Assert.LessOrEqual(top, 4.6f, "首领关平台不应超过跳跃可达高度");
                    }
                }
                Assert.IsTrue(hasGround, "首领关应有最下层地面");
            }
        }

        // ==================================================================
        // 28. 首领关：左右边界有挡板，玩家不会从最下层地面边缘掉出平台
        // ==================================================================
        [UnityTest]
        public IEnumerator ClimbLevel_BoundaryWalls_KeepPlayerInside()
        {
            yield return Boot();
            int climbIndex = LevelDatabase.IndexOf(0, 6);
            _gm.StartLevel(climbIndex);
            yield return null;
            LevelDef def = _gm.Level.Def;
            PlayerController p = PlayerController.Instance;
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();

            // 左边界：贴着左边缘一直往左推
            p.transform.position = new Vector3(0.45f, 0.63f, 0f);
            prb.SetVelocity(Vector2.zero);
            float t0 = Time.time;
            while (Time.time - t0 < 0.7f)
            {
                p.Health.Heal(100f);
                prb.SetVelocity(new Vector2(-6f, prb.GetVelocity().y));
                yield return null;
            }
            Assert.Greater(p.transform.position.x, 0.2f, "玩家应被左边界挡板挡住，不能走出地面左端");
            Assert.Greater(p.transform.position.y, -0.3f, "玩家不应从左边缘掉下去");
            Assert.IsFalse(p.Health.IsDead);

            // 右边界：贴着右边缘一直往右推
            p.transform.position = new Vector3(def.width - 0.45f, 0.63f, 0f);
            prb.SetVelocity(Vector2.zero);
            float t1 = Time.time;
            while (Time.time - t1 < 0.7f)
            {
                p.Health.Heal(100f);
                prb.SetVelocity(new Vector2(6f, prb.GetVelocity().y));
                yield return null;
            }
            Assert.Less(p.transform.position.x, def.width - 0.2f, "玩家应被右边界挡板挡住，不能走出地面右端");
            Assert.Greater(p.transform.position.y, -0.3f, "玩家不应从右边缘掉下去");
            Assert.IsFalse(p.Health.IsDead);
        }

        // ==================================================================
        // 29. 寻路：玩家在空中（跳跃）时，怪物不跟着起跳；玩家落地后才跳过缺口
        // ==================================================================
        [UnityTest]
        public IEnumerator Walkers_DontJump_While_PlayerIsAirborne()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;

            MovePlayerAway(35f);
            yield return null;
            Enemy rusher = Enemy.Spawn(EnemyKind.Rusher, new Vector2(18f, 0f));
            yield return null;

            // 玩家持续腾空 1.6 秒：冲锋兵走到缺口边缘就停住，不跟着起跳
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();
            float t0 = Time.time;
            while (Time.time - t0 < 1.6f)
            {
                p.Health.Heal(100f);
                prb.SetVelocity(new Vector2(0f, 8f));
                yield return null;
            }
            Assert.IsFalse(p.IsGrounded, "测试期间玩家应在空中");
            Assert.Greater(rusher.transform.position.x, 21.2f, "冲锋兵应走到缺口边缘");
            Assert.Less(rusher.transform.position.x, 22.2f, "玩家在空中时怪物不应跟着起跳跨过缺口");
            Assert.Less(rusher.transform.position.y, 1.0f, "玩家在空中时怪物应留在地面边缘");

            // 玩家落地后，怪物再跳过缺口继续追击
            float t1 = Time.time;
            while (Time.time - t1 < 7f && rusher.transform.position.x < 26.3f)
            {
                p.Health.Heal(100f);
                yield return null;
            }
            Assert.Greater(rusher.transform.position.x, 26.3f, "玩家落地后怪物应跳过缺口继续追击");
        }

        // ==================================================================
        // 30. 寻路：玩家在怪物下方时，怪物不跳出平台，直接走出平台边缘自然掉落到下层
        // ==================================================================
        [UnityTest]
        public IEnumerator Walkers_DropDown_WhenPlayerIsBelow()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;

            // 玩家在地面 x=18.5；冲锋兵站在薄平台上（中心 12，顶面 2.4，范围 [9.5,14.5]）
            // 它的右前方就是 4.4 高的可破坏高台：旧逻辑会跳上高台，新逻辑应直接走下平台掉到地面追玩家
            MovePlayerAway(18.5f);
            yield return new WaitForSeconds(0.3f);
            Assert.IsTrue(p.IsGrounded);
            Enemy rusher = Enemy.Spawn(EnemyKind.Rusher, new Vector2(12f, 2.4f));
            yield return null;

            float maxY = rusher.transform.position.y;
            float t0 = Time.time;
            while (Time.time - t0 < 3.5f && !(rusher.transform.position.y < 1.0f && Mathf.Abs(rusher.transform.position.x - 18.5f) < 1.5f))
            {
                p.Health.Heal(100f);
                maxY = Mathf.Max(maxY, rusher.transform.position.y);
                yield return null;
            }

            Assert.Less(maxY, 3.4f, "玩家在下方时怪物不应往上跳（实际最高 y=" + maxY.ToString("0.00") + "）");
            Assert.Less(rusher.transform.position.y, 1.1f, "怪物应已掉落到下层地面");
            Assert.Less(Mathf.Abs(rusher.transform.position.x - 18.5f), 1.5f, "怪物应落地后继续走到玩家身边");
        }

        private static int ActiveCracks(BreakablePlatform bp)
        {
            int n = 0;
            for (int i = 0; i < bp.transform.childCount; i++)
            {
                Transform t = bp.transform.GetChild(i);
                if (t.name.StartsWith("Crack") && t.gameObject.activeSelf) n++;
            }
            return n;
        }

        // ==================================================================
        // 31. 炸药可以破坏可破坏高台：每发削掉 1.5 耐久，裂缝随破坏程度逐段增加，两发炸塌
        // ==================================================================
        [UnityTest]
        public IEnumerator Bomb_DamagesBreakablePlatform_WithProgressiveCracks()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            // v5.0：1-1 每种地形只保留 1 块可破坏高台（18.5）；这里补一块远处的临时高台，验证爆炸范围外的高台不受影响
            GameObject farGo = new GameObject("FarBreakableHigh");
            farGo.transform.position = new Vector3(35f, 4.4f - 0.25f, 0f);
            SpriteFactory.AddSquare(farGo, new Color(0.45f, 0.37f, 0.28f, 1f), 1, 4f, 0.5f);
            BoxCollider2D farCol = farGo.AddComponent<BoxCollider2D>();
            farCol.size = Vector2.one;
            farGo.AddComponent<GroundMarker>();
            for (int ci = 0; ci < 10; ci++)
            {
                GameObject cr = SpriteFactory.CreateVisual(farGo.transform, "Crack" + ci, Vector3.zero, 0.08f, 0.2f,
                    new Color(0.10f, 0.07f, 0.05f, 0.8f), 3);
                cr.SetActive(false);
            }
            BreakablePlatform farInit = farGo.AddComponent<BreakablePlatform>();
            farInit.Init(3f, new Color(0.45f, 0.37f, 0.28f, 1f));
            yield return null;
            PlayerController p = PlayerController.Instance;
            MovePlayerAway(16f);   // 站在高台（18.5，顶面 4.4）左下方的地面
            yield return new WaitForSeconds(0.2f);

            BreakablePlatform target = null, far = null;
            foreach (BreakablePlatform bp in BreakablePlatform.All)
            {
                if (Mathf.Abs(bp.transform.position.x - 18.5f) < 0.2f) target = bp;
                if (Mathf.Abs(bp.transform.position.x - 35f) < 0.2f) far = bp;
            }
            Assert.IsNotNull(target, "应找到 (18.5, 4.4) 的可破坏高台");
            Assert.IsNotNull(far, "应找到 (35, 4.4) 的可破坏高台");

            int total = target.TotalCracks;
            Assert.GreaterOrEqual(total, 6, "高台应有足够多的裂缝段来表现破坏程度");
            Assert.AreEqual(3f, target.hp, 0.001f);
            Assert.AreEqual(0, target.VisibleCracks, "满血高台不应显示裂缝");
            Assert.AreEqual(0, ActiveCracks(target), "初始裂缝应全部隐藏");

            // 逐级裂缝：远处的高台每次受击掉 1 点耐久，裂缝段数应逐次增加
            float farHp = far.hp;
            far.Damage(1f);
            int afterOne = far.VisibleCracks;
            Assert.AreEqual(Mathf.CeilToInt(1f / 3f * total), afterOne, "第一次受击后应出现第一批裂缝");
            Assert.AreEqual(afterOne, ActiveCracks(far), "显示的裂缝段数应与破坏程度一致");
            far.Damage(1f);
            Assert.Greater(far.VisibleCracks, afterOne, "再次受击裂缝应继续增加");
            Assert.AreEqual(Mathf.CeilToInt(2f / 3f * total), far.VisibleCracks);
            Assert.IsFalse(far.Broken, "两次 1 点伤害后高台还不应坍塌");
            farHp = far.hp;

            // 第一发炸药：落到高台顶面爆炸 → 削掉 1.5 耐久，裂缝达到一半左右
            WeaponDef bomb = WeaponDatabase.Guns[3];
            Vector2 landing = new Vector2(18.5f, 4.4f);
            Projectile b1 = Projectile.LaunchThrown(bomb, p.ThrowOrigin, landing, 1f);
            Assert.IsNotNull(b1);
            float t0 = Time.time;
            while (b1 != null && Time.time - t0 < 3f) yield return null;
            yield return null;

            Assert.IsNotNull(target, "第一发炸药不应直接炸塌高台");
            Assert.AreEqual(3f - BreakablePlatform.BombDamage, target.hp, 0.01f, "炸药爆炸应削掉 1.5 点耐久（3 → 1.5）");
            int afterBomb = target.VisibleCracks;
            Assert.AreEqual(Mathf.CeilToInt(0.5f * total), afterBomb, "第一发炸药后裂缝应达到一半");
            Assert.AreEqual(afterBomb, ActiveCracks(target), "裂缝显示数量应与耐久损失一致");
            Assert.AreEqual(farHp, far.hp, 0.001f, "爆炸范围外的高台不应被炸药波及");

            // 第二发炸药：剩余 1.5 耐久清空 → 高台坍塌
            Projectile b2 = Projectile.LaunchThrown(bomb, p.ThrowOrigin, landing, 1f);
            Assert.IsNotNull(b2);
            float t1 = Time.time;
            while (b2 != null && Time.time - t1 < 3f) yield return null;
            yield return null;
            yield return null;

            Assert.IsTrue(target == null, "第二发炸药应把剩余 1.5 耐久的高台炸塌");
            Assert.IsFalse(BreakablePlatform.All.Contains(far) && far.Broken, "远处的高台不应受爆炸影响");
            Assert.IsNotNull(far, "爆炸范围外的高台仍应存在");
        }

        // ==================================================================
        // 32. 怪物生成位置收进平台内侧；不会因为站位 / 走向自己掉下平台
        // ==================================================================
        [UnityTest]
        public IEnumerator Walkers_SpawnClampedInside_AndDontWalkOffByThemselves()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;

            // 1) 出生点在平台 / 地面边缘：自动收进内侧（身体两侧至少留 0.35 格）
            Enemy r1 = Enemy.Spawn(EnemyKind.Rusher, new Vector2(9.52f, 2.4f));    // 薄平台 [9.5, 14.5] 左边缘
            yield return null;
            Assert.Greater(r1.transform.position.x, 9.5f + 0.41f + 0.34f, "贴着左边缘出生的冲锋兵应被收进平台内侧");
            Assert.Less(r1.transform.position.x, 10.6f);
            Enemy s1 = Enemy.Spawn(EnemyKind.Shield, new Vector2(14.48f, 2.4f));   // 薄平台右边缘
            yield return null;
            Assert.Less(s1.transform.position.x, 14.5f - 0.5f - 0.34f, "贴着右边缘出生的盾兵应被收进平台内侧");
            Assert.Greater(s1.transform.position.x, 13.2f);
            Enemy r2 = Enemy.Spawn(EnemyKind.Rusher, new Vector2(21.98f, 0f));     // 地面段 [0, 22] 的右端（再往外是缺口）
            yield return null;
            Assert.Less(r2.transform.position.x, 22f - 0.41f - 0.34f, "贴着地面缺口边缘出生的冲锋兵应被收进来");
            Enemy.DestroyAll();
            yield return null;

            // 2) 玩家在空中（且不在怪物下方）时：怪物走到平台边缘会停住，不会自己走出去掉下去
            Enemy rusher = Enemy.Spawn(EnemyKind.Rusher, new Vector2(12f, 2.4f));
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();
            float t0 = Time.time;
            while (Time.time - t0 < 1.2f)
            {
                p.Health.Heal(100f);
                p.transform.position = new Vector3(16f, 3.05f, 0f);   // 悬在薄平台右侧空中（脚底 2.45，与平台同高）
                prb.SetVelocity(Vector2.zero);
                yield return null;
            }
            Assert.IsFalse(p.IsGrounded, "测试期间玩家应在空中");
            Assert.Greater(rusher.transform.position.x, 13.7f, "冲锋兵应走到薄平台右边缘");
            Assert.Less(rusher.transform.position.x, 14.3f, "玩家在空中时怪物不应自己走出平台边缘");
            Assert.Greater(rusher.transform.position.y, 2.3f, "冲锋兵应仍站在薄平台上，没有掉下去");
        }

        // ==================================================================
        // 33. 符石数据：稀有度阶梯（每档 +15%~20%）与普通 / Boss 关掉落概率表
        // ==================================================================
        [Test]
        public void RuneDatabase_RarityLadder_And_DropTables()
        {
            for (int r = 1; r < RuneDatabase.RarityMul.Length; r++)
            {
                float ratio = RuneDatabase.RarityMul[r] / RuneDatabase.RarityMul[r - 1];
                Assert.GreaterOrEqual(ratio, 1.15f, "稀有度提升应在 15%–20% 之间");
                Assert.LessOrEqual(ratio, 1.20f);
            }
            Assert.AreEqual(5, RuneDatabase.RarityNames.Length, "白 / 绿 / 蓝 / 紫 / 橙 五档");
            Assert.AreEqual(15, RuneDatabase.Defs.Length, "10 种通用 + 5 种武器专属（v4.7 新增烟花炮「焰爆」）");
            Assert.AreEqual(15, RuneDatabase.Count);

            RuneDef z = RuneDatabase.DefOf("zhuohen");
            Assert.AreEqual(6.0f, RuneDatabase.ValueOf(z, 0), 0.001f);
            Assert.AreEqual(9.6f, RuneDatabase.ValueOf(z, 3), 0.001f);
            Assert.AreEqual(11.22f, RuneDatabase.ValueOf(z, 4), 0.01f);

            // 用均匀分布采样验证两张表：普通关 30/25/20/15/10；Boss 关 20/20/25/15/15
            int[] normal = new int[5];
            int[] boss = new int[5];
            const int N = 10000;
            for (int i = 0; i < N; i++)
            {
                float roll = (i + 0.5f) / N;
                normal[(int)RuneDatabase.RollRarity(false, roll)]++;
                boss[(int)RuneDatabase.RollRarity(true, roll)]++;
            }
            Assert.AreEqual(3000, normal[0], 3, "普通关白 30%");
            Assert.AreEqual(2500, normal[1], 3, "普通关绿 25%");
            Assert.AreEqual(2000, normal[2], 3, "普通关蓝 20%");
            Assert.AreEqual(1500, normal[3], 3, "普通关紫 15%");
            Assert.AreEqual(1000, normal[4], 3, "普通关橙 10%");
            // Boss 关原始权重 20/20/25/15/15（合计 95%）按比例归一化：约 21.05 / 21.05 / 26.32 / 15.79 / 15.79
            Assert.AreEqual(2105, boss[0], 4, "Boss 关白 ≈ 21.05%");
            Assert.AreEqual(2105, boss[1], 4, "Boss 关绿 ≈ 21.05%");
            Assert.AreEqual(2632, boss[2], 4, "Boss 关蓝 ≈ 26.32%");
            Assert.AreEqual(1579, boss[3], 4, "Boss 关紫 ≈ 15.79%");
            Assert.AreEqual(1579, boss[4], 4, "Boss 关橙 ≈ 15.79%");

            // 种类等概率：15 种
            Assert.AreEqual("zhuohen", RuneDatabase.RollStone(false, 0f, 0.0f).id);
            Assert.AreEqual("yanbao", RuneDatabase.RollStone(false, 0f, 0.999f).id);
            Assert.AreEqual((int)RuneRarity.White, RuneDatabase.RollStone(false, 0.0f, 0.5f).rarity);
            Assert.AreEqual((int)RuneRarity.Orange, RuneDatabase.RollStone(true, 0.95f, 0.5f).rarity);

            Assert.AreEqual(2, RuneDatabase.SalvageValue[0]);
            Assert.AreEqual(32, RuneDatabase.SalvageValue[4]);
        }

        // ==================================================================
        // 34. 符石大类套装：紫 + 才计件、大类 2/4/6 累进、绑定武器符石归攻击类、上限
        // ==================================================================
        [Test]
        public void RuneLoadout_PurpleGating_Sets_Caps_WeaponBinding()
        {
            MetaProgress meta = new MetaProgress();
            meta.MarkCleared(6);
            meta.MarkCleared(13);
            meta.MarkCleared(20);
            Assert.AreEqual(3, meta.UnlockedSlotCount, "通关首领关不再直接开槽（仍为基础 3 槽）");
            meta.talentRuneSlot = MetaProgress.TalentRuneSlotMax;
            Assert.AreEqual(6, meta.UnlockedSlotCount, "天赋「符石槽位」满级后 6 槽全开");

            // 1) 白 / 绿 / 蓝不计件：6 颗蓝连击只给数值（到 75% 上限），三大类件数均为 0
            for (int i = 0; i < 6; i++) meta.AddStone(new RuneStone("lianji", (int)RuneRarity.Blue, true));
            RuneLoadout lo = meta.BuildLoadout(1);
            Assert.AreEqual(0, lo.Count(RuneCategory.Attack), "白绿蓝不计入套装件数");
            Assert.IsFalse(lo.Set2(RuneCategory.Attack));
            Assert.IsFalse(lo.Set2(RuneCategory.Survival));
            Assert.IsFalse(lo.Set2(RuneCategory.Utility));
            Assert.AreEqual(0.75f, lo.ExtraHitChance, 0.0001f, "额外一击概率上限 75%");

            // 2) 大类计件 + 2/4/6 累进：4 紫 + 2 橙灼痕 = 攻击类 6 件
            meta.stones.Clear();
            for (int i = 0; i < 4; i++) meta.AddStone(new RuneStone("zhuohen", (int)RuneRarity.Purple, true));
            for (int i = 0; i < 2; i++) meta.AddStone(new RuneStone("zhuohen", (int)RuneRarity.Orange, true));
            lo = meta.BuildLoadout(1);
            Assert.AreEqual(6, lo.Count(RuneCategory.Attack), "紫 + 橙同类混算件数");
            Assert.IsTrue(lo.Set2(RuneCategory.Attack) && lo.Set4(RuneCategory.Attack) && lo.Set6(RuneCategory.Attack),
                "2 / 4 / 6 三档累进生效");
            Assert.AreEqual((9.6f * (1f + 0.7f + 0.49f + 0.343f) + 11.22f * (0.2401f + 0.16807f)) / 100f + 0.08f, lo.DamageBonus, 0.002f, "同种灼痕递减叠加（第 2 颗起 ×0.7）+ 攻击 2 件 +8%");
            Assert.AreEqual(0.10f, lo.ExtraHitChance, 0.0005f, "攻击 4 件：额外一击概率 +10%");
            Assert.AreEqual(0.70f, lo.ExtraHitRatio, 0.0005f, "攻击 4 件：额外一击伤害比例 0.5 + 0.2");
            Assert.AreEqual(0f, lo.WeaponFireRateBonus, 0.0001f, "拿火枪时不吃弓箭射速强化");
            Assert.AreEqual(2, lo.WeaponMagBonus, "攻击 4 件当前武器强化：拿火枪时弹匣 +2");
            Assert.AreEqual(0.85f, lo.WeaponReloadMul, 0.0001f, "攻击 4 件当前武器强化：拿火枪时装填时间 −15%");

            // 3) 绑定武器符石归入攻击类：只在使用对应武器时生效并计件
            meta.stones.Clear();
            meta.AddStone(new RuneStone("guantong", (int)RuneRarity.Purple, true));
            meta.AddStone(new RuneStone("guantong", (int)RuneRarity.Purple, true));
            RuneLoadout asMusket = meta.BuildLoadout(1);
            Assert.AreEqual(2, asMusket.Count(RuneCategory.Attack), "2 紫贯通按攻击类计 2 件");
            Assert.IsTrue(asMusket.Set2(RuneCategory.Attack));
            Assert.AreEqual(0.128f * 1.7f, asMusket.WeaponDamageBonus, 0.001f, "2 紫贯通：12.8% + 12.8% × 0.7（同种递减）= 21.76% 武器增伤");
            Assert.AreEqual(0.08f, asMusket.DamageBonus, 0.0005f, "贯通归攻击类：2 件即触发攻击 2 件套 +8%");
            RuneLoadout asBow = meta.BuildLoadout(0);
            Assert.AreEqual(0, asBow.Count(RuneCategory.Attack), "拿弓箭时贯通不计件");
            Assert.AreEqual(0f, asBow.WeaponDamageBonus, 0.0001f, "拿弓箭时贯通不生效");
            Assert.AreEqual(0f, asBow.DamageBonus, 0.0001f, "件数不足不触发攻击 2 件");

            // 3b) 同类混搭 + 绑定武器符石：1 紫风语 + 1 紫灼痕 = 攻击 2 件（拿弓箭）；换火枪后风语不计件
            meta.stones.Clear();
            meta.AddStone(new RuneStone("fengyu", (int)RuneRarity.Purple, true));
            meta.AddStone(new RuneStone("zhuohen", (int)RuneRarity.Purple, true));
            RuneLoadout mixedBow = meta.BuildLoadout(0);
            Assert.AreEqual(2, mixedBow.Count(RuneCategory.Attack), "风语 + 灼痕同类混搭 2 件");
            Assert.IsTrue(mixedBow.Set2(RuneCategory.Attack), "任意攻击类紫+ 2 件即可触发攻击 2 件套");
            Assert.AreEqual(0.128f, mixedBow.WeaponDamageBonus, 0.0005f, "风语 8% × 1.60 = 12.8% 只加弓箭伤害");
            RuneLoadout mixedMusket = meta.BuildLoadout(1);
            Assert.AreEqual(1, mixedMusket.Count(RuneCategory.Attack), "换火枪后风语不生效不计件");
            Assert.IsFalse(mixedMusket.Set2(RuneCategory.Attack));
            Assert.AreEqual(0f, mixedMusket.WeaponDamageBonus, 0.0001f, "风语只对弓箭增伤");

            // 4) 上限：吸血 8%、冷却缩减 45%、额外一击伤害 175%
            meta.stones.Clear();
            for (int i = 0; i < 6; i++) meta.AddStone(new RuneStone("jiqu", (int)RuneRarity.Orange, true));
            Assert.AreEqual(0.08f, meta.BuildLoadout(1).Lifesteal, 0.0001f, "吸血上限 8%");

            meta.stones.Clear();
            for (int i = 0; i < 6; i++) meta.AddStone(new RuneStone("xunjie", (int)RuneRarity.Orange, true));
            RuneLoadout x = meta.BuildLoadout(1);
            Assert.AreEqual(0.45f, x.Cdr, 0.0001f, "冷却缩减上限 45%");
            Assert.AreEqual(0f, x.SpellCdrExtra, 0.0001f, "总冷却已到上限时法术额外缩减不再叠加");

            meta.stones.Clear();
            for (int i = 0; i < 6; i++) meta.AddStone(new RuneStone("zhongji", (int)RuneRarity.Orange, true));
            Assert.AreEqual(1.75f, meta.BuildLoadout(1).ExtraHitRatio, 0.0001f, "额外一击伤害比例上限 175%");
        }

        private static void UnlockAllStoneSlots(MetaProgress meta)
        {
            meta.MarkCleared(LevelDatabase.IndexOf(0, 6));
            meta.MarkCleared(LevelDatabase.IndexOf(1, 6));
            meta.MarkCleared(LevelDatabase.IndexOf(2, 6));
        }

        private static void SetStones(MetaProgress meta, string[] ids, int[] rarities)
        {
            meta.stones.Clear();
            for (int i = 0; i < ids.Length; i++) meta.AddStone(new RuneStone(ids[i], rarities[i], true));
            if (RuneRuntime.Instance != null) RuneRuntime.Instance.RefreshLoadout();
        }

        private static string[] Fill(string id, int count)
        {
            string[] arr = new string[count];
            for (int i = 0; i < count; i++) arr[i] = id;
            return arr;
        }

        private static int[] FillInt(int value, int count)
        {
            int[] arr = new int[count];
            for (int i = 0; i < count; i++) arr[i] = value;
            return arr;
        }

        // ==================================================================
        // 35. 符石掉落：普通关 4 颗、Boss 关 8 颗、竞速 0 颗
        // ==================================================================
        [UnityTest]
        public IEnumerator LevelClear_DropsStones_Normal2_Boss4_Race0()
        {
            yield return Boot();
            MetaProgress meta = _gm.Meta;
            Assert.AreEqual(0, meta.stones.Count);

            // 普通关
            _gm.StartLevel(0);
            yield return null;
            PlayerController.Instance.transform.position = new Vector3(LevelDatabase.Levels[0].finishX + 1f, 1.2f, 0f);
            yield return null;
            yield return null;
            Assert.AreEqual(GameState.Result, _gm.State);
            Assert.IsTrue(_gm.LastResultWon);
            Assert.AreEqual(4, meta.stones.Count, "普通关通关应掉落 4 颗符石");
            foreach (RuneStone st in meta.stones)
            {
                Assert.IsNotNull(RuneDatabase.DefOf(st.id), "掉落的符石 id 应合法");
                Assert.IsTrue(st.rarity >= 0 && st.rarity <= 4);
                Assert.IsFalse(st.equipped, "新掉落的符石默认未镶嵌");
            }

            // 竞速：零掉落
            _gm.StartRace(0);
            yield return null;
            PlayerController.Instance.transform.position = new Vector3(LevelDatabase.Levels[0].finishX + 1f, 1.2f, 0f);
            yield return null;
            yield return null;
            Assert.AreEqual(GameState.Result, _gm.State);
            Assert.AreEqual(4, meta.stones.Count, "竞速通关不产生符石掉落");

            // Boss 关：8 颗
            _gm.StartLevel(LevelDatabase.IndexOf(0, 6));
            yield return null;
            Assert.IsNotNull(Enemy.Boss);
            Enemy.Boss.Health.Kill();
            yield return null;
            yield return null;
            Assert.AreEqual(GameState.Result, _gm.State);
            Assert.IsTrue(_gm.LastResultWon);
            Assert.AreEqual(12, meta.stones.Count, "Boss 关通关应掉落 8 颗符石（累计 4 + 8）");
        }

        // ==================================================================
        // 36. 符石效果（攻击 / 生存）：额外一击、吸血、护盾、急救、再生、灼烧
        // ==================================================================
        [UnityTest]
        public IEnumerator RuneEffects_ExtraHit_Lifesteal_Shield_Emergency_Burn()
        {
            yield return Boot();
            MetaProgress meta = _gm.Meta;
            UnlockAllStoneSlots(meta);

            // ---------- 4 紫连击 + 2 紫汲取：攻击 4 件（额外一击概率 +10%、伤害比例 +20%、弓箭射速 +15%）+ 生存 2 件（吸血 +2%） ----------
            SetStones(meta, new[] { "lianji", "lianji", "lianji", "lianji", "jiqu", "jiqu" }, FillInt(3, 6));
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            RuneLoadout lo = RuneRuntime.Instance.Loadout;
            Assert.AreEqual(4, lo.Count(RuneCategory.Attack), "4 紫连击 = 攻击类 4 件");
            Assert.AreEqual(2, lo.Count(RuneCategory.Survival), "2 紫汲取 = 生存类 2 件");
            Assert.AreEqual(0.75f, lo.ExtraHitChance, 0.001f, "4 紫连击 76.8% + 攻击 4 件 10% → 概率到上限 75%");
            Assert.AreEqual(0.70f, lo.ExtraHitRatio, 0.001f, "攻击 4 件：基础 0.5 + 0.2 = 0.7 倍");
            Assert.AreEqual(0.15f, lo.WeaponFireRateBonus, 0.0001f, "攻击 4 件当前武器强化：默认拿弓箭射速 +15%");
            Assert.AreEqual(2 * 0.032f + 0.01f, lo.Lifesteal, 0.001f, "2 紫汲取 3.2% × 2 + 生存 2 件 1% = 7.4%");

            // v5.3：射手会追击射程外 / 过远的玩家；本测试只把 dummy 当木桩，放在玩家 6 格内（不触发追击）并屏蔽开火计时
            Enemy dummy = Enemy.Spawn(EnemyKind.Shooter, new Vector2(8f, 0f));
            dummy.Health.Init(1000f);
            SetPrivateField(dummy, "_shootTimer", 999f);
            yield return null;
            p.Health.Init(100f);
            p.Health.currentHp = 50f;
            float hp0 = p.Health.currentHp;
            Random.InitState(20261217);
            float total = 0f;
            for (int i = 0; i < 20; i++)
            {
                float before = dummy.Health.currentHp;
                dummy.TakeDamage(10f, DamageSource.Gun, 1f);
                total += before - dummy.Health.currentHp;
            }
            Assert.Greater(total, 200f + 40f, "75% 概率的额外一击（0.7 倍）应明显抬高总伤害");
            Assert.Less(total, 200f + 20f * 10f * 0.7f + 1f, "额外一击按 0.7 倍结算：总伤害不应超过理论上限");
            Assert.AreEqual(hp0 + 200f * 0.074f, p.Health.currentHp, 0.8f, "吸血按直接伤害（20 × 10 = 200）的 7.4% 回血，额外一击不回血");
            Assert.LessOrEqual(p.Health.currentHp, 100f);

            // ---------- 2 紫壁垒 + 2 紫急救 + 2 紫再生：生存 6 件（2/4/6 档累进） ----------
            Enemy.DestroyAll();
            SetStones(meta, new[] { "bilei", "bilei", "jiji", "jiji", "zaisheng", "zaisheng" }, FillInt(3, 6));
            yield return null;
            lo = RuneRuntime.Instance.Loadout;
            Assert.AreEqual(6, lo.Count(RuneCategory.Survival), "3 种生存符石各 2 紫混搭 = 生存类 6 件");
            Assert.IsTrue(lo.Set2(RuneCategory.Survival) && lo.Set4(RuneCategory.Survival) && lo.Set6(RuneCategory.Survival));
            Assert.AreEqual(2 * 16f + 8f, lo.ShieldMax, 0.01f, "2 紫壁垒 16 × 2 + 生存 2 件 8 = 40（词条合计）");
            Assert.AreEqual(30f, RuneRuntime.Instance.EffectiveShieldMax, 0.01f, "v4.7 护盾总上限 = 最大生命 100 × 30% = 30");
            Assert.AreEqual(2 * 22.4f, lo.EmergencyHeal, 0.01f, "2 紫急救：22.4 × 2 = 44.8（奶量只来自词条）");
            Assert.AreEqual(2 * 0.4f + 0.3f, lo.RegenPerSec, 0.001f, "2 紫再生 0.4 × 2 + 生存 2 件 0.3 = 1.1/秒");

            // 急救：生命首次低于 50% 立刻回复（v5.9：冷却 60 秒 → 20 秒）
            Assert.AreEqual(20f, RuneRuntime.EmergencyCooldownSeconds, 0.0001f, "v5.9：急救冷却 20 秒（原 60 秒）");
            p.Health.Init(100f);
            p.Health.shield = 0f;
            p.Health.currentHp = 45f;
            yield return null;
            Assert.AreEqual(45f + 44.8f, p.Health.currentHp, 0.05f, "急救应回复 44.8 点（45 + 44.8 = 89.8）");
            Assert.Greater(RuneRuntime.Instance.EmergencyCooldown, 18f, "急救进入 20 秒冷却（触发后剩余约 20 秒）");
            Assert.LessOrEqual(RuneRuntime.Instance.EmergencyCooldown, 20f, "急救冷却不超过 20 秒");
            p.Health.currentHp = 45f;
            yield return new WaitForSeconds(0.25f);
            Assert.Less(p.Health.currentHp, 47f, "冷却中不再触发急救（只受脱战再生影响）");
            float hpA = p.Health.currentHp;
            yield return new WaitForSeconds(1.0f);
            Assert.AreEqual(hpA + lo.RegenPerSec * 2f, p.Health.currentHp, 0.5f, "再生：脱战每秒回复 1.1 点，生存 4 件脱战 ×2 = 2.2 点/秒");

            // 护盾：先吸收伤害（生存 4 件：护盾存在时受伤 −10%），击破后才扣血
            // v4.7：护盾总上限 = 最大生命 30%（100 → 30），词条合计 40 也会被压回 30
            p.Health.shield = lo.ShieldMax;
            yield return null;
            Assert.AreEqual(30f, p.Health.shield, 0.01f, "护盾上限封顶为最大生命 30%（40 → 30）");
            Assert.AreEqual(0.10f, p.Health.damageReduction, 0.0001f, "生存 4 件：护盾存在时减伤 10%");
            float hpB = p.Health.currentHp;
            p.Health.TakeDamage(20f, 0f);
            Assert.AreEqual(hpB, p.Health.currentHp, 0.01f, "护盾应完全吸收 20 点伤害（减伤后 18 点）");
            Assert.AreEqual(30f - 18f, p.Health.shield, 0.6f, "20 × 0.9 = 18 由护盾吸收");
            p.Health.TakeDamage(60f, 0f);
            Assert.AreEqual(hpB - 42f, p.Health.currentHp, 0.01f, "60 × 0.9 = 54：护盾吸收剩余 12，42 点打到生命");
            Assert.Less(p.Health.shield, 0.01f, "护盾被击破");

            // ---------- 6 紫灼痕：攻击 6 件（2 件 +8% 伤害，4 件额外一击，6 件点燃：3 秒 30% 灼烧） ----------
            Enemy.DestroyAll();
            SetStones(meta, Fill("zhuohen", 6), FillInt(3, 6));
            yield return null;
            lo = RuneRuntime.Instance.Loadout;
            Assert.AreEqual(0.096f * (1f + 0.7f + 0.49f + 0.343f + 0.2401f + 0.16807f) + 0.08f, lo.DamageBonus, 0.001f, "6 紫灼痕递减叠加 + 攻击 2 件 8%");
            Assert.IsTrue(lo.Set4(RuneCategory.Attack) && lo.Set6(RuneCategory.Attack));
            Enemy burnTarget = Enemy.Spawn(EnemyKind.Shooter, new Vector2(8f, 0f));
            burnTarget.Health.Init(200f);
            SetPrivateField(burnTarget, "_shootTimer", 999f);   // v5.3：放在玩家 6 格内不追击 + 不反击的木桩
            yield return null;
            float b0 = burnTarget.Health.currentHp;
            burnTarget.TakeDamage(20f, DamageSource.Gun, 1f);
            float afterHit = b0 - burnTarget.Health.currentHp;
            bool extraHit = Mathf.Abs(afterHit - 34f) < 0.05f;   // 攻击 4 件给 10% 额外一击（20 × 0.7 = 14），随机也可能不触发
            Assert.IsTrue(Mathf.Abs(afterHit - 20f) < 0.05f || extraHit, "命中伤害应为 20（触发额外一击时 34），不再有高血 +25% 条件加成");
            Assert.IsTrue(burnTarget.IsBurning, "攻击 6 件：造成伤害后点燃目标");
            float burnBaseDamage = extraHit ? afterHit - 20f : afterHit;   // 灼烧按最后一次命中（额外一击会刷新覆盖）结算
            yield return new WaitForSeconds(3.4f);
            float burnDealt = b0 - burnTarget.Health.currentHp - afterHit;
            Assert.AreEqual(burnBaseDamage * 0.30f, burnDealt, 0.8f, "3 秒灼烧应造成最后一次命中伤害的 30%");
        }

        // ==================================================================
        // 37. 符石效果（功能 / 复活）：迅捷、回流、收割、回响施法、浴火
        // ==================================================================
        [UnityTest]
        public IEnumerator RuneEffects_Cdr_HitKillCdr_Echo_And_Revive()
        {
            yield return Boot();
            MetaProgress meta = _gm.Meta;
            UnlockAllStoneSlots(meta);

            // 2 紫迅捷 + 2 紫回流（4 颗紫功能类 = 功能 4 件套；未到 6 件，不触发回响 / 涌动）
            SetStones(meta, new[] { "xunjie", "xunjie", "huiliu", "huiliu" }, FillInt(3, 6));
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            RuneLoadout lo = RuneRuntime.Instance.Loadout;
            Assert.AreEqual(4, lo.Count(RuneCategory.Utility), "2 迅捷 + 2 回流混搭 = 功能类 4 件");
            Assert.IsTrue(lo.Set4(RuneCategory.Utility));
            Assert.IsFalse(lo.Set6(RuneCategory.Utility));
            Assert.AreEqual(2 * 0.096f + 0.05f, lo.Cdr, 0.002f, "2 紫迅捷 19.2% + 功能 2 件 5% = 24.2%");
            Assert.AreEqual(0.392f, RuneRuntime.Instance.SpellCooldownReduction(), 0.002f, "功能 4 件：法术冷却额外 −15% → 39.2%");
            Assert.AreEqual(2 * 0.19f + 0.06f, lo.HitCdr, 0.002f, "2 紫回流：每颗 0.192 → 0.19（两位小数），0.19 × 2 + 功能 2 件 0.06 = 0.44 秒/次");

            SpellCaster caster = SelectSpell(SpellId.Fireball);
            float baseCd = caster.Current.cooldown;
            Assert.IsTrue(caster.TryCast(new Vector2(10f, 1f)));
            float cd0 = caster.CooldownRemaining(caster.CurrentIndex);
            Assert.AreEqual(baseCd * 0.608f, cd0, 0.01f, "迅捷：法术冷却 = 基础 × (1 − 39.2%)");

            // 回流：命中一次减 0.44 秒（目标放在火球爆炸范围外，避免火球自己触发一次）
            Enemy hitTarget = Enemy.Spawn(EnemyKind.Shooter, new Vector2(16f, 0f));
            hitTarget.Health.Init(1000f);
            yield return null;
            float before = caster.CooldownRemaining(caster.CurrentIndex);
            hitTarget.TakeDamage(10f, DamageSource.Spell, 0f);
            float after = caster.CooldownRemaining(caster.CurrentIndex);
            Assert.AreEqual(before - 0.44f, after, 0.06f, "回流：命中一次减少 0.44 秒冷却");

            // 收割：2 紫收割 → 功能 2 件；每次击杀减 1.9 秒（击杀后重置回流预算，不影响结果）
            Enemy.DestroyAll();
            SetStones(meta, new[] { "shouge", "shouge" }, new[] { 3, 3 });
            yield return null;
            lo = RuneRuntime.Instance.Loadout;
            Assert.AreEqual(2, lo.Count(RuneCategory.Utility));
            Assert.AreEqual(2 * 0.8f + 0.3f, lo.KillCdr, 0.002f, "2 紫收割：0.8 × 2 + 功能 2 件 0.3 = 1.9 秒");
            caster.ResetCooldowns();
            Assert.IsTrue(caster.TryCast(new Vector2(10f, 1f)));
            float cdBeforeKill = caster.CooldownRemaining(caster.CurrentIndex);
            Enemy victim = Enemy.Spawn(EnemyKind.Shooter, new Vector2(16f, 0f));
            yield return null;
            victim.Health.Kill();
            yield return null;
            float cdAfterKill = caster.CooldownRemaining(caster.CurrentIndex);
            Assert.AreEqual(cdBeforeKill - 1.9f, cdAfterKill, 0.08f, "收割：击杀一次减少 1.9 秒冷却");
            Enemy.DestroyAll();

            // 回响施法（6 紫功能类 = 功能 6 件）：每 12 秒下一次施法不进入冷却
            SetStones(meta, Fill("xunjie", 6), FillInt(3, 6));
            yield return null;
            Assert.IsTrue(RuneRuntime.Instance.Loadout.Set6(RuneCategory.Utility));
            caster.ResetCooldowns();
            Assert.IsTrue(caster.TryCast(new Vector2(10f, 1f)));
            Assert.AreEqual(0f, caster.CooldownRemaining(caster.CurrentIndex), 0.001f, "回响施法：本次施法不进入冷却");
            Assert.IsTrue(caster.TryCast(new Vector2(10f, 1f)));
            Assert.Greater(caster.CooldownRemaining(caster.CurrentIndex), 0f, "12 秒内的下一次施法正常进入冷却");

            // 浴火（6 紫生存类 = 生存 6 件）：每关首次死亡以 25% 生命复活；第二次死亡正常结算
            SetStones(meta, Fill("zaisheng", 6), FillInt(3, 6));
            yield return null;
            Assert.IsTrue(RuneRuntime.Instance.Loadout.Set6(RuneCategory.Survival));
            Assert.IsTrue(RuneRuntime.Instance.ReviveAvailable);
            p.Health.Init(100f);
            p.Health.Kill();
            yield return null;
            Assert.AreEqual(GameState.Playing, _gm.State, "浴火：首次死亡应复活而不是结算");
            Assert.AreEqual(25f, p.Health.currentHp, 0.1f, "以 25% 生命复活");
            Assert.IsFalse(RuneRuntime.Instance.ReviveAvailable, "每关只能复活一次");
            p.Health.Kill();
            yield return null;
            Assert.AreEqual(GameState.Result, _gm.State, "第二次死亡正常结算");
            Assert.IsFalse(_gm.LastResultWon);
        }

        // ==================================================================
        // 38. 武器专属符石：贯通（弹匣 / 贯穿）、震爆（溅射眩晕）、爆裂（二次爆破）
        // ==================================================================
        [UnityTest]
        public IEnumerator WeaponRunes_Mag_Pierce_StunSplash_DoubleBomb()
        {
            yield return Boot();
            MetaProgress meta = _gm.Meta;
            UnlockAllStoneSlots(meta);

            // 6 紫贯通（归攻击类）：拿火枪时攻击类 6 件 → 攻击 4 件火枪弹匣 +2、攻击 6 件火枪「贯穿」
            SetStones(meta, Fill("guantong", 6), FillInt(3, 6));
            yield return StartCleanLevel(0);
            PlayerShooter shooter = PlayerShooter.Instance;
            Assert.AreEqual(8, shooter.GetGun(1).MaxAmmo, "攻击 4 件（当前武器火枪）：弹匣 6 → 8");
            Assert.AreEqual(WeaponDatabase.Guns[0].magSize, shooter.GetGun(0).MaxAmmo, "弓箭不受火枪攻击套强化影响");
            Assert.AreEqual(0, RuneRuntime.Instance.Loadout.Count(RuneCategory.Attack), "默认拿弓箭时贯通不生效不计件");
            shooter.SelectSlot(1);   // 切到火枪后贯通才生效并计入攻击类
            yield return null;
            Assert.AreEqual(6, RuneRuntime.Instance.Loadout.Count(RuneCategory.Attack), "拿火枪时 6 紫贯通 = 攻击类 6 件");
            Assert.IsTrue(RuneRuntime.Instance.Loadout.Set6(RuneCategory.Attack));
            RuneRuntime.Instance.Loadout.ExtraHitChance = 0f;   // 攻击 4 件自带 10% 额外一击：本节验证固定伤害，先关闭随机额外一击

            MovePlayerAway(10f);   // v5.3：玩家靠近，避免木桩射手追击移动
            Enemy e1 = Enemy.Spawn(EnemyKind.Shooter, new Vector2(14f, 0f));
            Enemy e2 = Enemy.Spawn(EnemyKind.Shooter, new Vector2(16f, 0f));
            e1.Health.Init(200f);
            e2.Health.Init(200f);
            yield return null;
            WeaponDef musket = WeaponDatabase.Guns[1];
            Projectile.Launch(musket, new Vector2(10f, 0.6f), Vector2.right, false, 1f, false, false, null,
                1f, 1f, true, false, false);
            yield return new WaitForSeconds(0.5f);
            Assert.AreEqual(200f - musket.damage, e1.Health.currentHp, 0.01f, "贯穿：第一个敌人吃全额 14");
            Assert.AreEqual(200f - musket.damage * 0.75f, e2.Health.currentHp, 0.01f, "贯穿：第二个敌人 −25%（14 → 10.5）");

            // 震爆 6 件：溅射命中击退 + 眩晕
            Enemy.DestroyAll();
            yield return null;
            Enemy stunTarget = Enemy.Spawn(EnemyKind.Rusher, new Vector2(14f, 0f));
            stunTarget.Health.Init(200f);
            yield return null;
            float xBefore = stunTarget.Center.x;
            Projectile.DealExplosion(new Vector2(13.2f, 0.6f), 2.2f, 13f, ProjectileKind.Shell, false, null, true);
            Assert.AreEqual(200f - 13f, stunTarget.Health.currentHp, 0.01f);
            Assert.IsTrue(stunTarget.IsStunned, "震爆 6 件：溅射命中应眩晕 0.5 秒");
            yield return new WaitForSeconds(0.25f);
            Assert.Greater(stunTarget.Center.x, xBefore + 0.1f, "震爆 6 件：应把敌人向右击退");

            // 爆裂 6 件：炸药 0.4 秒后原地再爆炸一次（50% 伤害）
            Enemy.DestroyAll();
            yield return null;
            Enemy bombTarget = Enemy.Spawn(EnemyKind.Shooter, new Vector2(18f, 0f));
            bombTarget.Health.Init(300f);
            MovePlayerAway(12.5f);   // v5.3：玩家站到炸弹落点 5.5 格外、目标射手 5.5 格内 → 目标不追击，玩家不被爆炸波及
            SetPrivateField(bombTarget, "_shootTimer", 999f);
            yield return null;
            WeaponDef bomb = WeaponDatabase.Guns[3];
            Projectile.LaunchThrown(bomb, new Vector2(16f, 4f), new Vector2(18f, 0f), 1f, false, false, 1f, true);
            yield return new WaitForSeconds(1.8f);
            float bombDealt = 300f - bombTarget.Health.currentHp;
            Assert.GreaterOrEqual(bombDealt, bomb.damage * 1.5f - 0.5f, "爆裂 6 件：二次爆破再造成 50% 伤害（56 + 28 = 84）");
            Assert.LessOrEqual(bombDealt, bomb.damage * 1.5f + bomb.damage * 0.30f + 0.5f, "攻击 6 件另附余烬灼烧（最多该次伤害 30% = 16.8）");
        }

        // ==================================================================
        // 39. 防守关（2-4 等）与挑战竞技场：地面全覆盖并延伸到关卡边界外，没有能掉出去的地面边缘
        // ==================================================================
        [Test]
        public void DefendLevels_And_ChallengeArenas_FullCoverage_NoFallEdges()
        {
            System.Collections.Generic.List<LevelDef> defs = new System.Collections.Generic.List<LevelDef>();
            for (int ch = 0; ch < LevelDatabase.ChapterCount; ch++)
            {
                LevelDef def = LevelDatabase.Levels[LevelDatabase.IndexOf(ch, 3)];
                Assert.AreEqual(LevelType.Defend, def.type, "每章第 4 关是防守关");
                defs.Add(def);
            }
            defs.Add(LevelDatabase.CreateChallengeArena("高分挑战", 300f, 14));
            defs.Add(LevelDatabase.CreateChallengeArena("生存模式", 9999f, 14));

            foreach (LevelDef def in defs)
            {
                bool hasGround = false;
                foreach (PlatformSpec p in def.platforms)
                {
                    float left = p.x - p.width * 0.5f;
                    float right = p.x + p.width * 0.5f;
                    if (!p.oneWay && !p.breakable && p.height > 5f)
                    {
                        hasGround = true;
                        Assert.LessOrEqual(left, -2f, def.name + "：地面应向关卡左边界外延伸，不能留有会掉出去的地面边缘");
                        Assert.GreaterOrEqual(right, def.width + 2f, def.name + "：地面应向关卡右边界外延伸，不能留有会掉出去的地面边缘");
                    }
                }
                Assert.IsTrue(hasGround, def.name + " 应有最下层地面");
            }
        }

        // ==================================================================
        // 40. 防守关 2-4：左右边界有挡板，玩家不会从地面边缘掉出去；出怪点仍在场地内侧
        // ==================================================================
        [UnityTest]
        public IEnumerator DefendLevel_2_4_BoundaryWalls_KeepPlayerInside()
        {
            yield return Boot();
            int defendIndex = LevelDatabase.IndexOf(1, 3);   // 2-4
            _gm.StartLevel(defendIndex);
            yield return null;
            LevelDef def = _gm.Level.Def;
            Assert.AreEqual(LevelType.Defend, def.type);
            Assert.AreEqual("2-4", def.Code);
            PlayerController p = PlayerController.Instance;
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();

            // 左边界：贴着左边缘一直往左推
            p.transform.position = new Vector3(0.45f, 0.63f, 0f);
            prb.SetVelocity(Vector2.zero);
            float t0 = Time.time;
            while (Time.time - t0 < 0.7f)
            {
                p.Health.Heal(100f);
                prb.SetVelocity(new Vector2(-6f, prb.GetVelocity().y));
                yield return null;
            }
            Assert.Greater(p.transform.position.x, 0.2f, "玩家应被左边界挡板挡住，不能走出地面左端");
            Assert.Greater(p.transform.position.y, -0.3f, "玩家不应从左边缘掉下去");
            Assert.IsFalse(p.Health.IsDead);

            // 右边界：贴着右边缘一直往右推
            p.transform.position = new Vector3(def.width - 0.45f, 0.63f, 0f);
            prb.SetVelocity(Vector2.zero);
            float t1 = Time.time;
            while (Time.time - t1 < 0.7f)
            {
                p.Health.Heal(100f);
                prb.SetVelocity(new Vector2(6f, prb.GetVelocity().y));
                yield return null;
            }
            Assert.Less(p.transform.position.x, def.width - 0.2f, "玩家应被右边界挡板挡住，不能走出地面右端");
            Assert.Greater(p.transform.position.y, -0.3f, "玩家不应从右边缘掉下去");
            Assert.IsFalse(p.Health.IsDead);

            // 右侧出怪点位于挡板内侧（敌人不会被挡在场地外）
            float spawnX = def.width - 1.2f;
            Assert.Less(spawnX, def.width - 0.6f, "右侧出怪点应在右边界挡板内侧");
        }

        // ==================================================================
        // 41. 首领战：多重血条——打空一条回满进入下一条、硬直无敌、最后一条打空才通关
        // ==================================================================
        [UnityTest]
        public IEnumerator Boss_MultiBars_BreakAndDie()
        {
            yield return Boot();
            int bossIndex = LevelDatabase.IndexOf(0, 6);
            _gm.StartLevel(bossIndex);
            yield return null;

            Enemy boss = Enemy.Boss;
            Assert.IsNotNull(boss, "首领关应生成首领");
            Assert.AreEqual(Enemy.BossBarCount, boss.BossBarTotal, "首领有多条血条");
            Assert.AreEqual(Enemy.BossBarCount, boss.BossBarsRemaining);
            Assert.GreaterOrEqual(Enemy.BossBarCount, 3, "多重血条至少 3 条");
            float barHp = boss.Health.maxHp;
            Assert.Greater(barHp, 100f);

            // 一击打空第一条血：不死亡，回满进入下一条
            boss.TakeDamage(barHp + 50f, DamageSource.Spell, 0f);
            Assert.IsTrue(boss.IsAlive, "第一条血打空后首领不应死亡");
            Assert.AreEqual(Enemy.BossBarCount - 1, boss.BossBarsRemaining, "剩余血条应减 1");
            Assert.AreEqual(barHp, boss.Health.currentHp, 0.01f, "下一条血条回满");
            Assert.AreEqual(GameState.Playing, _gm.State, "血条破碎不应触发通关");

            // 破碎硬直期间无敌
            boss.TakeDamage(barHp + 50f, DamageSource.Spell, 0f);
            Assert.AreEqual(Enemy.BossBarCount - 1, boss.BossBarsRemaining, "硬直期间不应继续掉血条");
            Assert.AreEqual(barHp, boss.Health.currentHp, 0.01f);

            // 硬直结束（1.5 秒）→ 打空第二条
            yield return new WaitForSeconds(1.65f);
            boss.TakeDamage(barHp + 50f, DamageSource.Spell, 0f);
            Assert.AreEqual(1, boss.BossBarsRemaining, "第二条血打空后应只剩最后一条");
            Assert.IsTrue(boss.IsAlive);

            // 最后一条血打空 → 通关
            yield return new WaitForSeconds(1.65f);
            boss.TakeDamage(barHp + 50f, DamageSource.Spell, 0f);
            yield return null;
            yield return null;
            Assert.AreEqual(GameState.Result, _gm.State, "最后一条血打空才结算通关");
            Assert.IsTrue(_gm.LastResultWon);
            Assert.IsNull(Enemy.Boss);
        }

        // ==================================================================
        // 42. 首领战：召唤小怪、召唤分身（本体不可选中、击杀分身本体现身）、蓄力攻击
        // ==================================================================
        [UnityTest]
        public IEnumerator Boss_Summon_Clones_Untargetable_And_Beam()
        {
            yield return Boot();
            _gm.StartLevel(LevelDatabase.IndexOf(0, 6));
            yield return null;

            Enemy boss = Enemy.Boss;
            PlayerController p = PlayerController.Instance;
            Assert.IsNotNull(boss);
            Assert.AreEqual(1, Enemy.All.Count, "首领关开局只有首领本体，没有预置小怪");

            bool sawBeamCharge = false, sawBeamRelease = false, sawSummon = false, sawMinion = false;
            bool sawClone = false, cloneBlockedDamage = false, sawCloneKilled = false;
            int peakMinions = 0, peakClones = 0;
            float bossYBeforeClone = boss.transform.position.y;
            float cloneWait = 0f;
            bool clonesSpawned = false;

            Time.timeScale = 2f;
            float t0 = Time.time;
            while (Time.time - t0 < 32f && boss != null && boss.IsAlive)
            {
                p.Health.Heal(100f);

                if (boss.IsChargingBeam) sawBeamCharge = true;
                if (boss.BossUsedBeam) sawBeamRelease = true;
                if (boss.BossUsedSummon) sawSummon = true;

                int nowMinions = 0, nowClones = 0;
                for (int i = 0; i < Enemy.All.Count; i++)
                {
                    Enemy e = Enemy.All[i];
                    if (e == null || e == boss) continue;
                    if (e.Kind != EnemyKind.Boss) { sawMinion = true; nowMinions++; }
                    else nowClones++;
                }
                if (nowMinions > peakMinions) peakMinions = nowMinions;
                if (nowClones > peakClones) peakClones = nowClones;

                if (boss.IsUntargetable)
                {
                    if (!clonesSpawned)
                    {
                        clonesSpawned = true;
                        bossYBeforeClone = boss.transform.position.y;
                    }
                    sawClone = true;
                    if (!cloneBlockedDamage)
                    {
                        cloneBlockedDamage = true;
                        float before = boss.Health.currentHp;
                        boss.TakeDamage(50f, DamageSource.Gun, 1f);
                        Assert.AreEqual(before, boss.Health.currentHp, 0.001f, "分身阶段本体不可选中，不应受到伤害");
                        Assert.Greater(boss.ActiveCloneCount, 0, "分身阶段应有存活的分身");
                    }

                    // 分身阶段先等 0.45 秒：本体应停在原地（不能因关闭碰撞体而穿过地面掉下去）
                    cloneWait += Time.deltaTime;
                    if (cloneWait < 0.45f)
                    {
                        Assert.Greater(boss.transform.position.y, bossYBeforeClone - 0.25f, "分身阶段本体应留在原地，不能下坠消失");
                        yield return null;
                        continue;
                    }

                    // 击杀全部分身 → 本体现身
                    for (int i = Enemy.All.Count - 1; i >= 0; i--)
                    {
                        Enemy c = Enemy.All[i];
                        if (c != null && c.IsClone) c.Health.Kill();
                    }
                    sawCloneKilled = true;
                }
                yield return null;
            }
            Time.timeScale = 1f;

            Assert.IsTrue(sawBeamCharge, "首领应出现蓄力预警阶段");
            Assert.IsTrue(sawBeamRelease, "首领应释放过蓄力攻击");
            Assert.IsTrue(sawSummon, "首领应使用过召唤小怪");
            Assert.IsTrue(sawMinion, "召唤应产生小怪");
            Assert.GreaterOrEqual(peakMinions, Enemy.BossSummonCount, "第一章首领一次召唤的小怪数量应翻倍为 4 只（同屏峰值 " + peakMinions + "）");
            Assert.GreaterOrEqual(peakClones, 2, "首领应同时召出至少 2 个分身");
            Assert.IsTrue(sawClone, "首领应召唤过分身");
            Assert.IsTrue(sawCloneKilled, "测试应击杀过分身");
            Assert.IsNotNull(boss);
            Assert.IsTrue(boss.IsAlive);
            Assert.IsFalse(boss.IsUntargetable, "分身全部被击杀后本体应恢复可选中");
            Assert.AreEqual(0, boss.ActiveCloneCount);
            Assert.Less(Mathf.Abs(boss.transform.position.y - bossYBeforeClone), 0.35f, "本体现身后应回到分身阶段前的位置（不消失、不坠落）");

            // 本体现身后可以正常受伤
            float hpBefore = boss.Health.currentHp;
            boss.TakeDamage(10f, DamageSource.Gun, 1f);
            Assert.Less(boss.Health.currentHp, hpBefore, "本体现身后应能受到伤害");
        }

        // ==================================================================
        // 42b. 分身阶段本体不再站桩：继续远程（追踪激光 / 蓄力冲击波）与近战；分身也会远程射击
        // ==================================================================
        [UnityTest]
        public IEnumerator Boss_ClonePhase_BossKeepsAttacking_AndClonesShoot()
        {
            yield return Boot();
            _gm.StartLevel(LevelDatabase.IndexOf(0, 6));
            yield return null;
            Enemy boss = Enemy.Boss;
            PlayerController p = PlayerController.Instance;
            Assert.IsNotNull(boss);

            // 直接进入召唤分身
            SetPrivateField(boss, "_bossActionStep", 5);
            SetPrivateField(boss, "_bossAtkCd", 0f);
            float wait = 0f;
            while (!boss.IsUntargetable && wait < 2f) { wait += Time.deltaTime; yield return null; }
            Assert.IsTrue(boss.IsUntargetable, "首领应进入分身阶段");

            List<Enemy> clones = new List<Enemy>();
            for (int i = 0; i < Enemy.All.Count; i++)
                if (Enemy.All[i] != null && Enemy.All[i].IsClone) clones.Add(Enemy.All[i]);
            Assert.GreaterOrEqual(clones.Count, 2, "应召出至少 2 个分身");

            // 把玩家放到最左侧分身左边 4 格（同一地面）：保证分身在射程内且视线不被掩体挡住
            float leftCloneX = float.MaxValue;
            for (int i = 0; i < clones.Count; i++) leftCloneX = Mathf.Min(leftCloneX, clones[i].transform.position.x);
            p.transform.position = new Vector3(leftCloneX - 4f, clones[0].transform.position.y - 0.8f, 0f);

            float[] lastShootTimer = new float[clones.Count];
            for (int i = 0; i < clones.Count; i++) lastShootTimer[i] = clones[i].ShootTimerRemaining;

            bool bossAttacked = false, cloneShot = false;
            float t0 = Time.time;
            while (Time.time - t0 < 6f && boss.IsUntargetable)
            {
                p.Health.Heal(100f);   // 测试不关心玩家死活，避免玩家阵亡后敌人 AI 提前返回

                if (boss.IsChargingBeam || boss.IsAimingLaser || boss.IsMeleeWindingUp) bossAttacked = true;

                for (int i = 0; i < clones.Count; i++)
                {
                    Enemy c = clones[i];
                    if (c == null || !c.IsAlive) continue;
                    float now = c.ShootTimerRemaining;
                    // 远程出手会把间隔重置为约 1.5~2.1 秒；被掩体 / 距离挡住只重试 0.25 秒，不算出手
                    if (now > 0.8f && lastShootTimer[i] < 0.5f) cloneShot = true;
                    lastShootTimer[i] = now;
                }
                yield return null;
            }

            Assert.IsTrue(bossAttacked, "分身阶段本体应继续施放远程招式（或进入近战前摇），不能站桩");
            Assert.IsTrue(cloneShot, "分身除近战外也应发射弹丸远程攻击");
        }

        // ==================================================================
        // 43. 图鉴数据：枪械 / 法术 / 怪物 / 首领条目齐全，数值与数据库同步
        // ==================================================================
        [Test]
        public void Codex_Data_Complete_And_Synced()
        {
            Assert.AreEqual(WeaponDatabase.Guns.Length, CodexDatabase.Weapons.Length, "枪械图鉴应覆盖全部枪械");
            for (int i = 0; i < CodexDatabase.Weapons.Length; i++)
            {
                CodexEntry e = CodexDatabase.Weapons[i];
                Assert.AreEqual(WeaponDatabase.Guns[i].displayName, e.name);
                Assert.IsFalse(string.IsNullOrEmpty(e.tag));
                Assert.IsFalse(string.IsNullOrEmpty(e.summary));
                Assert.GreaterOrEqual(e.stats.Length, 5, "枪械应展示至少 5 条数值");
            }

            Assert.AreEqual(SpellDatabase.Spells.Length, CodexDatabase.Spells.Length, "法术图鉴应覆盖全部法术");
            for (int i = 0; i < CodexDatabase.Spells.Length; i++)
            {
                Assert.AreEqual(SpellDatabase.Spells[i].displayName, CodexDatabase.Spells[i].name);
                Assert.GreaterOrEqual(CodexDatabase.Spells[i].stats.Length, 3);
            }

            Assert.AreEqual(5, CodexDatabase.Monsters.Length, "怪物图鉴：冲锋兵 / 射手 / 盾兵 / 飞行怪 / 飞行自爆兵");
            Assert.AreEqual("冲锋兵", CodexDatabase.Monsters[0].name);
            Assert.AreEqual("射手", CodexDatabase.Monsters[1].name);
            Assert.AreEqual("盾兵", CodexDatabase.Monsters[2].name);
            Assert.AreEqual("飞行怪", CodexDatabase.Monsters[3].name);
            Assert.AreEqual("飞行自爆兵", CodexDatabase.Monsters[4].name);
            Assert.IsTrue(CodexDatabase.Monsters[4].summary.Contains("引信"), "自爆兵图鉴应说明引信延迟可躲避");
            foreach (CodexEntry m in CodexDatabase.Monsters)
            {
                Assert.IsFalse(string.IsNullOrEmpty(m.summary));
                Assert.GreaterOrEqual(m.stats.Length, 4);
            }

            Assert.AreEqual(LevelDatabase.BossNames.Length, CodexDatabase.Bosses.Length, "首领图鉴应覆盖三章首领");
            for (int i = 0; i < CodexDatabase.Bosses.Length; i++)
            {
                CodexEntry b = CodexDatabase.Bosses[i];
                Assert.AreEqual(LevelDatabase.BossNames[i], b.name);
                Assert.IsNotNull(b.moves);
                Assert.GreaterOrEqual(b.moves.Length, 5, "首领图鉴应列出全部招式机制");
                Assert.IsFalse(string.IsNullOrEmpty(b.summary));
            }

            // 符石图鉴：15 种符石齐全，列出 5 档稀有度的中间值与 ±10% 波动范围、套装效果
            Assert.AreEqual(RuneDatabase.Count, CodexDatabase.Runes.Length, "符石图鉴应覆盖全部 15 种符石");
            for (int i = 0; i < CodexDatabase.Runes.Length; i++)
            {
                RuneDef def = RuneDatabase.Defs[i];
                CodexEntry r = CodexDatabase.Runes[i];
                Assert.AreEqual(def.name, r.name, "符石图鉴顺序与 RuneDatabase 一致");
                Assert.IsFalse(string.IsNullOrEmpty(r.tag));
                Assert.IsFalse(string.IsNullOrEmpty(r.summary));
                Assert.AreEqual(7, r.stats.Length, "符石图鉴应展示 5 档稀有度 + 波动规则 + 计件规则");
                Assert.IsTrue(r.stats[5].Contains("20%"), "符石图鉴应写明最大值 / 最小值概率 20%");
                for (int ra = 0; ra < 5; ra++)
                {
                    Assert.IsTrue(r.stats[ra].Contains(RuneDatabase.ValueRangeText(def, ra)),
                        def.name + " 图鉴应展示 " + RuneDatabase.RarityNames[ra] + " 档波动范围");
                }
                Assert.IsNotNull(r.moves);
                Assert.GreaterOrEqual(r.moves.Length, 3, "符石图鉴应列出大类套装效果");
                Assert.IsTrue(r.tag.StartsWith(RuneDatabase.CategoryNames[(int)def.category]), "符石标签应标注统一后的三大类之一");
                Assert.AreEqual(RuneDatabase.SetText(def.category, 2), r.moves[r.moves.Length - 3].Substring(4));
                Assert.AreEqual(RuneDatabase.SetText(def.category, 4), r.moves[r.moves.Length - 2].Substring(4));
                Assert.AreEqual(RuneDatabase.SetText(def.category, 6), r.moves[r.moves.Length - 1].Substring(4));
            }
            Assert.IsTrue(CodexDatabase.Runes[RuneDatabase.Zhuohen].stats[3].Contains("+8.64% ~ +10.56%"), "紫灼痕图鉴范围正确");
            Assert.IsTrue(CodexDatabase.Runes[RuneDatabase.Fengyu].tag.Contains("绑定 弓箭"), "绑定武器符石应标注绑定武器");
            Assert.IsTrue(CodexDatabase.Runes[RuneDatabase.Fengyu].tag.StartsWith("攻击类"), "绑定武器符石归入攻击类");
            Assert.AreEqual(RuneCategory.Attack, RuneDatabase.DefOf("fengyu").category);
            Assert.AreEqual(RuneCategory.Attack, RuneDatabase.DefOf("guantong").category);
            Assert.AreEqual(RuneCategory.Attack, RuneDatabase.DefOf("zhenbao").category);
            Assert.AreEqual(RuneCategory.Attack, RuneDatabase.DefOf("baolie").category);
            Assert.IsTrue(CodexDatabase.Runes[RuneDatabase.Zhuohen].stats[6].Contains("大类"), "图鉴计件规则应写明按大类计件");
        }

        // ==================================================================
        // 43b. 符石大类统一：只有攻击 / 生存 / 功能三类，跨种混搭按大类计数触发套装
        // ==================================================================
        [Test]
        public void RuneCategories_UnifiedThree_MixedKindsTriggerByCategory()
        {
            Assert.AreEqual(3, RuneDatabase.CategoryCount);
            Assert.AreEqual(3, RuneDatabase.CategoryNames.Length);
            CollectionAssert.AreEqual(new[] { "攻击", "生存", "功能" }, RuneDatabase.CategoryNames, "符石种类统一为攻击 / 生存 / 功能三类");
            Assert.AreEqual(3, System.Enum.GetValues(typeof(RuneCategory)).Length, "RuneCategory 只有 3 个值（不再有武器类）");

            int[] perCat = new int[RuneDatabase.CategoryCount];
            for (int i = 0; i < RuneDatabase.Count; i++)
            {
                RuneDef d = RuneDatabase.Defs[i];
                Assert.IsTrue((int)d.category >= 0 && (int)d.category < RuneDatabase.CategoryCount, d.name + " 必须归属三大类之一");
                perCat[(int)d.category]++;
            }
            CollectionAssert.AreEqual(new[] { 8, 4, 3 }, perCat, "攻击类 8 种（含 5 种绑定武器，v4.7 新增焰爆）/ 生存类 4 种 / 功能类 3 种");

            // 2+2+2 跨种混搭：攻击 2（灼痕 + 连击）、生存 2（再生 + 壁垒）、功能 2（迅捷 + 回流）
            MetaProgress m = new MetaProgress();
            m.MarkCleared(6); m.MarkCleared(13); m.MarkCleared(20);
            m.AddStone(new RuneStone("zhuohen", (int)RuneRarity.Purple, true));
            m.AddStone(new RuneStone("lianji", (int)RuneRarity.Purple, true));
            m.AddStone(new RuneStone("zaisheng", (int)RuneRarity.Purple, true));
            m.AddStone(new RuneStone("bilei", (int)RuneRarity.Purple, true));
            m.AddStone(new RuneStone("xunjie", (int)RuneRarity.Purple, true));
            m.AddStone(new RuneStone("huiliu", (int)RuneRarity.Purple, true));
            RuneLoadout lo = m.BuildLoadout(1);
            Assert.AreEqual(2, lo.Count(RuneCategory.Attack), "攻击类 2 件（不同符石混搭）");
            Assert.AreEqual(2, lo.Count(RuneCategory.Survival), "生存类 2 件（不同符石混搭）");
            Assert.AreEqual(2, lo.Count(RuneCategory.Utility), "功能类 2 件（不同符石混搭）");
            Assert.IsTrue(lo.Set2(RuneCategory.Attack) && !lo.Set4(RuneCategory.Attack), "三类各自 2 件套生效、未到 4 件");
            Assert.IsTrue(lo.Set2(RuneCategory.Survival) && !lo.Set4(RuneCategory.Survival));
            Assert.IsTrue(lo.Set2(RuneCategory.Utility) && !lo.Set4(RuneCategory.Utility));
            Assert.AreEqual(0.096f + 0.08f, lo.DamageBonus, 0.0005f, "攻击 2 件：紫灼痕 9.6% + 套装全部伤害 +8%");
            Assert.AreEqual(0.4f + 0.3f, lo.RegenPerSec, 0.001f, "生存 2 件：紫再生 0.4 + 套装每秒回复 0.3");
            Assert.AreEqual(16f + 8f, lo.ShieldMax, 0.001f, "生存 2 件：紫壁垒 16 + 套装护盾上限 8");
            Assert.AreEqual(0.01f, lo.Lifesteal, 0.0005f, "生存 2 件：吸血 +1%");
            Assert.AreEqual(0.096f + 0.05f, lo.Cdr, 0.0005f, "功能 2 件：紫迅捷 9.6% + 套装冷却缩减 5%");
            Assert.AreEqual(0.19f + 0.06f, lo.HitCdr, 0.0005f, "功能 2 件：紫回流 0.19 + 套装命中减 CD 0.06 秒");
            Assert.AreEqual(0.30f, lo.KillCdr, 0.0005f, "功能 2 件：击杀减 CD +0.3 秒");

            // 营地总览按大类统计紫+ 件数（不区分武器绑定）
            int[] overview = RuneDatabase.CountEquippedPurplePlusByCategory(m);
            CollectionAssert.AreEqual(new[] { 2, 2, 2 }, overview);
        }

        // ==================================================================
        // 44. 图鉴入口：主菜单可进入图鉴并返回，不生成玩家 / 关卡
        // ==================================================================
        [UnityTest]
        public IEnumerator Codex_State_OpensAndReturnsToMainMenu()
        {
            yield return Boot();
            _gm.EnterMainMenu();
            yield return null;
            Assert.AreEqual(GameState.MainMenu, _gm.State);

            _gm.OpenCodex();
            yield return null;
            Assert.AreEqual(GameState.Codex, _gm.State, "应进入图鉴状态");
            Assert.IsNull(PlayerController.Instance, "图鉴界面不应生成玩家");
            Assert.IsNull(Enemy.Boss, "图鉴界面不应生成首领");

            _gm.EnterMainMenu();
            yield return null;
            Assert.AreEqual(GameState.MainMenu, _gm.State, "应从图鉴返回主菜单");
        }

        // ==================================================================
        // 45. 首领数值：单条血条 1060（3 条总血 3180 / 3625 / 4070）、接触 21.6、砸地 16.8、冲击波 26.4
        // ==================================================================
        [UnityTest]
        public IEnumerator Boss_HpAndDamage_Plus15Percent()
        {
            Assert.AreEqual(1060f, Enemy.BossBaseHp, 0.01f, "首领单条血条 1060（总血约 3180）");
            Assert.AreEqual(21.6f, Enemy.BossBaseTouchDamage, 0.01f, "首领接触伤害 18 × 1.2 = 21.6");
            Assert.AreEqual(16.8f, Enemy.BossSlamDamage, 0.01f, "砸地伤害 14 × 1.2 = 16.8");
            Assert.AreEqual(26.4f, Enemy.BossBeamDamage, 0.01f, "蓄力冲击波伤害 22 × 1.2 = 26.4");
            Assert.AreEqual(0.15f, Enemy.BossHitMaxHpBonus, 0.0001f, "首领命中额外造成玩家最大生命 15% 的伤害（v4.7：20% → 15%）");

            yield return Boot();
            _gm.StartLevel(LevelDatabase.IndexOf(0, 6));   // 1-7：章节倍率 1.00
            yield return null;
            Enemy boss = Enemy.Boss;
            PlayerController p = PlayerController.Instance;
            Assert.IsNotNull(boss);
            Assert.AreEqual(1060f, boss.Health.maxHp, 0.01f, "首领单条血条应为 1060");
            Assert.AreEqual(1060f, boss.Health.currentHp, 0.01f);

            // 贴到首领身边：等它近战前摇结束，玩家应受到 21.6 基础伤害 + 15% 最大生命（100 × 15% = 15） = 36.6
            p.transform.position = new Vector3(boss.Center.x - 1.6f, 0.63f, 0f);
            float hp0 = p.Health.currentHp;
            float t0 = Time.time;
            while (p.Health.currentHp >= hp0 - 0.01f && Time.time - t0 < 1.6f)
            {
                yield return null;
            }
            float meleeExpected = Enemy.BossBaseTouchDamage + p.Health.maxHp * Enemy.BossHitMaxHpBonus;
            Assert.AreEqual(hp0 - meleeExpected, p.Health.currentHp, 0.05f,
                "首领近战命中应造成 21.6 + 15% 最大生命 = 36.6 点伤害（实际 " + meleeExpected.ToString("0.0") + "）");
        }

        // ==================================================================
        // 46. 高分挑战：怪在玩家正上方的高台上不再原地踏步，会走到平台边缘跳下 / 落下追击
        // ==================================================================
        [UnityTest]
        public IEnumerator HighScore_Walker_OnPlatform_AbovePlayer_DropsDownInsteadOfStuck()
        {
            yield return Boot();
            _gm.StartHighScore();          // 挑战竞技场：左侧薄平台中心 x=5、顶面 2.2、宽 4.8（2.6 ~ 7.4）
            yield return null;
            PlayerController p = PlayerController.Instance;

            // 玩家站在地面 x=5（薄平台正下方），不向右走 → 不触发刷怪
            p.transform.position = new Vector3(5f, 0.63f, 0f);
            p.Health.Heal(100f);
            yield return null;

            Enemy rusher = Enemy.Spawn(EnemyKind.Rusher, new Vector2(5f, 2.2f));
            Enemy shield = Enemy.Spawn(EnemyKind.Shield, new Vector2(5.6f, 2.2f));
            yield return null;
            Assert.Greater(rusher.transform.position.y, 2.3f, "冲锋兵应站在薄平台上");
            Assert.Greater(shield.transform.position.y, 2.3f, "盾兵应站在薄平台上");

            // 等最多 4 秒：两只怪都应离开平台落到地面，并追到玩家身边（而不是停在玩家正上方）
            float t0 = Time.time;
            while (Time.time - t0 < 4f)
            {
                p.Health.Heal(100f);
                bool rDown = rusher == null || !rusher.IsAlive || rusher.transform.position.y < 1.0f;
                bool sDown = shield == null || !shield.IsAlive || shield.transform.position.y < 1.0f;
                if (rDown && sDown) break;
                yield return null;
            }
            Assert.IsTrue(rusher == null || !rusher.IsAlive || rusher.transform.position.y < 1.0f,
                "冲锋兵不应卡在平台上（实际 y=" + (rusher != null ? rusher.transform.position.y.ToString("0.00") : "null") + "）");
            Assert.IsTrue(shield == null || !shield.IsAlive || shield.transform.position.y < 1.0f,
                "盾兵不应卡在平台上（实际 y=" + (shield != null ? shield.transform.position.y.ToString("0.00") : "null") + "）");

            // 落地后继续接近玩家（盾兵移速较慢，多给一点时间）
            yield return new WaitForSeconds(2.4f);
            if (rusher != null && rusher.IsAlive)
                Assert.Less(Mathf.Abs(rusher.transform.position.x - p.transform.position.x), 1.8f, "冲锋兵落地后应追到玩家身边");
            if (shield != null && shield.IsAlive)
                Assert.Less(Mathf.Abs(shield.transform.position.x - p.transform.position.x), 2.2f, "盾兵落地后应追到玩家身边");
        }

        // ==================================================================
        // 47. 符石背包排序：默认（获得顺序）/ 按种类 / 按稀有度
        // ==================================================================
        [Test]
        public void RuneStones_SortByCategory_And_ByRarity()
        {
            MetaProgress m = new MetaProgress();
            m.AddStone(new RuneStone("jiqu", (int)RuneRarity.White));      // 0 生存 · 白
            m.AddStone(new RuneStone("zhuohen", (int)RuneRarity.Purple));   // 1 攻击 · 紫
            m.AddStone(new RuneStone("fengyu", (int)RuneRarity.Blue));      // 2 武器 · 蓝
            m.AddStone(new RuneStone("xunjie", (int)RuneRarity.Orange));    // 3 功能 · 橙
            m.AddStone(new RuneStone("lianji", (int)RuneRarity.Green));     // 4 攻击 · 绿

            List<int> def = m.SortedStoneIndices(0);
            Assert.AreEqual(5, def.Count);
            for (int i = 0; i < 5; i++) Assert.AreEqual(i, def[i], "默认排序保持获得顺序");

            // 按种类：攻击（紫灼痕 → 蓝风语 → 绿连击，同种类内稀有度高在前；风语绑定弓箭仍归攻击类）→ 生存 → 功能
            List<int> byCat = m.SortedStoneIndices(1);
            Assert.AreEqual(1, byCat[0], "攻击 · 紫（同种类内稀有度高在前）");
            Assert.AreEqual(2, byCat[1], "攻击 · 蓝风语（绑定弓箭归入攻击类）");
            Assert.AreEqual(4, byCat[2], "攻击 · 绿连击");
            Assert.AreEqual(0, byCat[3], "生存");
            Assert.AreEqual(3, byCat[4], "功能");

            // 按稀有度：橙 → 紫 → 蓝 → 绿 → 白
            List<int> byRarity = m.SortedStoneIndices(2);
            Assert.AreEqual(3, byRarity[0], "橙");
            Assert.AreEqual(1, byRarity[1], "紫");
            Assert.AreEqual(2, byRarity[2], "蓝");
            Assert.AreEqual(4, byRarity[3], "绿");
            Assert.AreEqual(0, byRarity[4], "白");
        }

        // ==================================================================
        // 48. Esc 暂停：战斗中冻结时间与操作，继续游戏恢复；暂停中可切换投掷瞄准方式
        // ==================================================================
        [UnityTest]
        public IEnumerator Pause_FreezesCombat_Resumes_And_TogglesAimMode()
        {
            yield return Boot();
            // 非战斗状态（营地）不能暂停
            _gm.TogglePause();
            Assert.IsFalse(_gm.Paused, "只有战斗中才能暂停");
            Assert.AreEqual(1f, Time.timeScale, 0.001f);

            _gm.StartLevel(0);
            yield return null;
            Assert.AreEqual(GameState.Playing, _gm.State);
            Assert.IsFalse(_gm.Paused);
            PlayerController p = PlayerController.Instance;
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();

            // 给玩家一个水平速度后暂停：玩家不应再移动
            prb.SetVelocity(new Vector2(6f, prb.GetVelocity().y));
            _gm.TogglePause();
            Assert.IsTrue(_gm.Paused, "战斗中 Esc 应进入暂停");
            Assert.AreEqual(0f, Time.timeScale, 0.001f, "暂停时 timeScale 应为 0");
            float px = p.transform.position.x;
            float playing0 = _gm.PlayingTime;
            float run0 = _gm.RunTime;

            // 暂停中等待 0.25 秒真实时间：计时不前进、玩家不移动
            float real0 = Time.unscaledTime;
            while (Time.unscaledTime - real0 < 0.25f) yield return null;
            Assert.AreEqual(playing0, _gm.PlayingTime, 0.001f, "暂停时战斗计时不应前进");
            Assert.AreEqual(run0, _gm.RunTime, 0.001f, "暂停时局内计时不应前进");
            Assert.Less(Mathf.Abs(p.transform.position.x - px), 0.08f, "暂停时玩家不应继续移动");

            // 暂停界面下方可切换投掷瞄准方式，且不解除暂停
            ThrowAimMode mode0 = ThrowSolver.AimMode;
            _gm.ToggleAimMode();
            Assert.AreNotEqual(mode0, ThrowSolver.AimMode, "暂停中应可切换投掷物瞄准方式");
            Assert.IsTrue(_gm.Paused, "切换瞄准方式不应解除暂停");
            Assert.AreEqual(0f, Time.timeScale, 0.001f);
            _gm.ToggleAimMode();
            Assert.AreEqual(mode0, ThrowSolver.AimMode, "再次切换应回到原瞄准方式");

            // 继续游戏：恢复时间流速与输入
            _gm.TogglePause();
            Assert.IsFalse(_gm.Paused, "再次按 Esc / 继续游戏应退出暂停");
            Assert.AreEqual(1f, Time.timeScale, 0.001f, "继续游戏应恢复 timeScale");
            yield return new WaitForSeconds(0.2f);
            Assert.Greater(_gm.PlayingTime, playing0, "继续后战斗计时应恢复前进");
        }

        // ==================================================================
        // 49. 暂停菜单「退回主界面」：结束当前战斗、清空关卡并恢复 timeScale
        // ==================================================================
        [UnityTest]
        public IEnumerator Pause_QuitToMainMenu_ClearsRunAndRestoresTime()
        {
            yield return Boot();
            _gm.StartLevel(0);
            yield return null;
            Assert.AreEqual(GameState.Playing, _gm.State);
            Assert.IsNotNull(_gm.Level.Def, "应已进入关卡");

            _gm.TogglePause();
            Assert.IsTrue(_gm.Paused);
            _gm.QuitToMainMenu();
            yield return null;

            Assert.AreEqual(GameState.MainMenu, _gm.State, "暂停菜单退回应回到主界面");
            Assert.IsFalse(_gm.Paused, "回主界面后不应保持暂停状态");
            Assert.AreEqual(1f, Time.timeScale, 0.001f, "回主界面后 timeScale 应恢复为 1");
            Assert.IsNull(PlayerController.Instance, "主界面不应保留玩家");
            Assert.IsNull(_gm.Level.Def, "当前关卡应已清空");
            Assert.AreEqual(0, Enemy.All.Count, "场上敌人应已清空");
        }

        // ==================================================================
        // 50. 首领追踪激光：准星先跟随玩家移动，随后停下并锁定；锁定后侧移离开光路可躲开
        // ==================================================================
        [UnityTest]
        public IEnumerator Boss_AimLaser_TracksPlayer_ThenLocksReticle_AndDodgeAfterLock()
        {
            yield return Boot();
            _gm.StartLevel(LevelDatabase.IndexOf(0, 6));
            yield return null;

            Enemy boss = Enemy.Boss;
            PlayerController p = PlayerController.Instance;
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();
            Vector2 home = new Vector2(24f, 0.63f);
            System.Action<Vector2> place = pos =>
            {
                p.transform.position = new Vector3(pos.x, pos.y, 0f);
                prb.SetVelocity(Vector2.zero);
            };

            bool fired = false, trackSeen = false, lockSeen = false, reticleHeld = false;
            Vector2 firstTrack = Vector2.zero, lastTrack = Vector2.zero;
            Vector2 lockTarget = Vector2.zero, dodgePos = Vector2.zero;
            float trackPhase = 0f;
            float hpAtFire = -1f;
            float lockStartRemain = -1f;

            Time.timeScale = 2f;
            float t0 = Time.time;
            while (Time.time - t0 < 16f && boss != null && boss.IsAlive && !fired)
            {
                if (!boss.IsAimingLaser)
                {
                    p.Health.Heal(100f);
                    place(home);
                    yield return null;
                    continue;
                }

                if (!boss.IsAimLaserLocked)
                {
                    // 追踪阶段：玩家沿地面左右移动，准星应跟着走
                    p.Health.Heal(100f);
                    trackPhase += Time.deltaTime * 2.6f;
                    Vector2 target = new Vector2(home.x + Mathf.Sin(trackPhase) * 2.2f, home.y);
                    place(target);
                    yield return null;
                    if (boss.IsAimingLaser && !boss.IsAimLaserLocked)
                    {
                        if (!trackSeen) { trackSeen = true; firstTrack = boss.AimLaserReticlePos; }
                        lastTrack = boss.AimLaserReticlePos;
                        Assert.Less(Vector2.Distance(lastTrack, target), 0.6f, "追踪阶段准星应跟着玩家移动");
                        continue;
                    }
                    if (!boss.IsAimingLaser) continue;
                    // 这一帧刚好进入锁定：立即记录并躲开（不额外等一帧，避免批量模式偶发卡帧跳过整个锁定窗口）
                }

                // 锁定阶段：立刻沿垂直于光路的方向离开 2.6 格，不再回血；锁定窗口改回 1 倍速保证有多帧可验证
                if (!lockSeen)
                {
                    lockSeen = true;
                    Time.timeScale = 1f;
                    lockTarget = boss.AimLaserReticlePos;
                    Vector2 dir = boss.AimLaserDir;
                    dodgePos = lockTarget + new Vector2(-dir.y, dir.x) * 2.6f;
                    lockStartRemain = boss.AimLaserTimeRemaining;
                }
                place(dodgePos);
                yield return null;
                if (!boss.IsAimingLaser)
                {
                    fired = true;
                    hpAtFire = p.Health.currentHp;
                    break;
                }
                // 距锁定开始已过 0.15 秒：确认玩家已经离开，而准星仍停在锁定位置
                if (lockStartRemain - boss.AimLaserTimeRemaining > 0.15f)
                {
                    reticleHeld = true;
                    Assert.Less(Vector2.Distance(boss.AimLaserReticlePos, lockTarget), 0.01f, "锁定后准星应停止移动");
                }
            }
            Time.timeScale = 1f;

            Assert.IsTrue(trackSeen, "应观察到追踪激光的追踪阶段");
            Assert.Greater(Vector2.Distance(firstTrack, lastTrack), 0.35f,
                "追踪阶段准星应随玩家移动（实际位移 " + Vector2.Distance(firstTrack, lastTrack).ToString("0.00") + "）");
            Assert.IsTrue(lockSeen, "追踪结束后准星应进入锁定阶段");
            Assert.IsTrue(reticleHeld, "应验证锁定后准星在玩家离开时保持不动");
            Assert.IsTrue(fired, "锁定闪烁结束后应发射法术激光");
            Assert.IsTrue(boss.BossUsedAimLaser, "应标记使用过追踪激光");
            Assert.Greater(Vector2.Distance(dodgePos, lockTarget), 2.0f);
            Assert.AreEqual(100f, hpAtFire, 0.01f, "锁定后离开光路应躲开激光、不受伤");

            // 路径判定：锁定位置在光路上，离开 2.6 格后已不在光路上
            Assert.IsTrue(Enemy.IsPointOnAimLaser(lockTarget, boss.AimLaserOrigin, boss.AimLaserDir,
                Enemy.BossAimLaserLength, Enemy.BossAimLaserHalfWidth), "锁定准星应位于激光路径上");
            Assert.IsFalse(Enemy.IsPointOnAimLaser(dodgePos, boss.AimLaserOrigin, boss.AimLaserDir,
                Enemy.BossAimLaserLength, Enemy.BossAimLaserHalfWidth), "侧移后的位置应离开激光路径");
        }

        // ==================================================================
        // 51. 首领追踪激光：站在锁定准星上不躲，发射瞬间受到 30 点法术激光伤害
        // ==================================================================
        [UnityTest]
        public IEnumerator Boss_AimLaser_StayingOnLockedReticle_TakesDamage()
        {
            yield return Boot();
            _gm.StartLevel(LevelDatabase.IndexOf(0, 6));
            yield return null;

            Enemy boss = Enemy.Boss;
            PlayerController p = PlayerController.Instance;
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();
            Vector2 home = new Vector2(24f, 0.63f);
            System.Action<Vector2> place = pos =>
            {
                p.transform.position = new Vector3(pos.x, pos.y, 0f);
                prb.SetVelocity(Vector2.zero);
            };

            bool lockSeen = false, fired = false;
            Vector2 lockTarget = Vector2.zero;
            float hpAtFire = -1f;

            Time.timeScale = 2f;
            float t0 = Time.time;
            while (Time.time - t0 < 16f && boss != null && boss.IsAlive && !fired)
            {
                if (!boss.IsAimingLaser || !boss.IsAimLaserLocked)
                {
                    p.Health.Heal(100f);
                    place(home);
                    yield return null;
                    continue;
                }

                if (!lockSeen)
                {
                    lockSeen = true;
                    lockTarget = boss.AimLaserReticlePos;
                }
                // 锁定后原地不动、不回血：应吃满激光伤害
                place(lockTarget);
                yield return null;
                if (!boss.IsAimingLaser)
                {
                    fired = true;
                    hpAtFire = p.Health.currentHp;
                    break;
                }
            }
            Time.timeScale = 1f;

            Assert.IsTrue(lockSeen, "应进入激光锁定阶段");
            Assert.IsTrue(fired, "应发射法术激光");
            float laserExpected = Enemy.BossAimLaserDamage + p.Health.maxHp * Enemy.BossHitMaxHpBonus;
            Assert.AreEqual(100f - laserExpected, hpAtFire, 0.05f,
                "站在锁定准星上不躲，应受到 " + Enemy.BossAimLaserDamage + " 基础 + 20% 最大生命 = " + laserExpected + " 点伤害");
        }

        // ==================================================================
        // 52. 首领追踪激光：锁定后原地不动，但在发射前用冲刺无敌帧（0.15 秒）可以无伤穿过
        // ==================================================================
        [UnityTest]
        public IEnumerator Boss_AimLaser_DashInvulnerability_AvoidsDamage()
        {
            yield return Boot();
            _gm.StartLevel(LevelDatabase.IndexOf(0, 6));
            yield return null;

            Enemy boss = Enemy.Boss;
            PlayerController p = PlayerController.Instance;
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();
            Vector2 home = new Vector2(24f, 0.63f);
            System.Action<Vector2> place = pos =>
            {
                p.transform.position = new Vector3(pos.x, pos.y, 0f);
                prb.SetVelocity(Vector2.zero);
            };

            bool lockSeen = false, fired = false, dashedAtLock = false;
            Vector2 lockTarget = Vector2.zero;
            float hpAtFire = -1f;

            Time.timeScale = 2f;
            float t0 = Time.time;
            while (Time.time - t0 < 16f && boss != null && boss.IsAlive && !fired)
            {
                if (!boss.IsAimingLaser || !boss.IsAimLaserLocked)
                {
                    p.Health.Heal(100f);
                    place(home);
                    yield return null;
                    continue;
                }

                if (!lockSeen)
                {
                    lockSeen = true;
                    lockTarget = boss.AimLaserReticlePos;
                }
                place(lockTarget);

                // 激光即将发射（剩余 ≤ 0.13 秒）时给一次与冲刺相同的 0.15 秒无敌帧，并留在原地不动
                if (!dashedAtLock && boss.AimLaserTimeRemaining <= 0.13f)
                {
                    dashedAtLock = true;
                    p.Health.GrantInvulnerability(p.dashInvulnerability);
                }
                yield return null;
                if (!boss.IsAimingLaser)
                {
                    fired = true;
                    hpAtFire = p.Health.currentHp;
                    break;
                }
            }
            Time.timeScale = 1f;

            Assert.IsTrue(lockSeen && dashedAtLock, "应在锁定即将结束时触发冲刺无敌帧");
            Assert.IsTrue(fired, "应发射法术激光");
            Assert.AreEqual(100f, hpAtFire, 0.01f, "锁定后原地用冲刺无敌帧可以无伤躲开激光");
        }

        // ==================================================================
        // 53. 首领压制强化配置：召唤小怪数量 / 上限翻倍，命中附加 15% 最大生命伤害（v4.7）
        // ==================================================================
        [Test]
        public void Boss_SummonDoubled_And_HitBonusConfig()
        {
            Assert.AreEqual(0.15f, Enemy.BossHitMaxHpBonus, 0.0001f, "命中额外伤害 = 玩家最大生命的 15%（v4.7）");
            Assert.AreEqual(4, Enemy.BossSummonCount, "第一章每次召唤小怪 2 → 4 只");
            Assert.AreEqual(6, Enemy.BossSummonCountLater, "第二章及以后每次召唤小怪 3 → 6 只");
            Assert.AreEqual(8, Enemy.BossMinionCap, "同屏召唤小怪上限 4 → 8 只");
            Assert.AreEqual(Enemy.BossSummonCount * 2, Enemy.BossMinionCap, "同屏上限应能容纳翻倍后的第一章召唤量");

            // 附加伤害按玩家最大生命计算，与基础伤害合并为一次命中：
            // 近战 21.6 + 15 = 36.6；砸地 16.8 + 15 = 31.8；冲击波 26.4 + 15 = 41.4；追踪激光 30 + 15 = 45
            const float maxHp = 100f;
            Assert.AreEqual(36.6f, Enemy.BossBaseTouchDamage + maxHp * Enemy.BossHitMaxHpBonus, 0.01f);
            Assert.AreEqual(31.8f, Enemy.BossSlamDamage + maxHp * Enemy.BossHitMaxHpBonus, 0.01f);
            Assert.AreEqual(41.4f, Enemy.BossBeamDamage + maxHp * Enemy.BossHitMaxHpBonus, 0.01f);
            Assert.AreEqual(45.0f, Enemy.BossAimLaserDamage + maxHp * Enemy.BossHitMaxHpBonus, 0.01f);
        }

        // ==================================================================
        // 54. 符石数值波动：±10% 正态分布、高于 / 低于中间值各 50%、最大值（与最小值）20%、保留两位小数
        // ==================================================================
        [Test]
        public void RuneStones_ValueVariance_NormalDistribution_Max20_TwoDecimals()
        {
            Assert.AreEqual(0.10f, RuneDatabase.ValueVariance, 0.0001f, "波动范围：中间值 ±10%");
            Assert.AreEqual(0.20f, RuneDatabase.ValueMaxProbability, 0.0001f, "最大值概率改为 20%");

            // 截断分位点：roll ≥ 0.80 取最大 +10%，roll ≤ 0.20 取最小 −10%，0.5 为中间值
            Assert.AreEqual(1.10f, RuneDatabase.RollValueMul(0.80f), 0.0001f, "≥0.80（20%）取最大值 +10%");
            Assert.AreEqual(1.10f, RuneDatabase.RollValueMul(0.85f), 0.0001f);
            Assert.AreEqual(1.10f, RuneDatabase.RollValueMul(0.999f), 0.0001f);
            Assert.AreEqual(0.90f, RuneDatabase.RollValueMul(0.20f), 0.0001f, "≤0.20（20%）取最小值 −10%");
            Assert.AreEqual(1.00f, RuneDatabase.RollValueMul(0.5f), 0.0005f, "0.5 为中间值");
            Assert.Less(RuneDatabase.RollValueMul(0.35f), 1f, "低于 0.5 → 低于中间值");
            Assert.Greater(RuneDatabase.RollValueMul(0.65f), 1f, "高于 0.5 → 高于中间值");
            Assert.Less(RuneDatabase.RollValueMul(0.799f), 1.10f - 0.0001f, "0.80 以下不应直接封顶");
            Assert.Greater(RuneDatabase.RollValueMul(0.201f), 0.90f + 0.0001f, "0.20 以上不应直接保底");

            // 正态分位数：z(0.80) ≈ 0.841621 → σ = 0.10 / z ≈ 0.118818
            float z80 = 0.841621234f;
            float sigma = 0.10f / z80;
            Assert.AreEqual(1f + 0.253347f * sigma, RuneDatabase.RollValueMul(0.60f), 0.0007f, "60% 分位应符合正态分布");
            Assert.AreEqual(1f - 0.253347f * sigma, RuneDatabase.RollValueMul(0.40f), 0.0007f, "40% 分位应关于中间值对称");
            Assert.AreEqual(1f + 0.524401f * sigma, RuneDatabase.RollValueMul(0.70f), 0.0007f, "70% 分位应符合正态分布");
            Assert.AreEqual(1f - 0.524401f * sigma, RuneDatabase.RollValueMul(0.30f), 0.0007f);

            // 均匀网格采样：验证 20% 封顶、20% 保底、上下各 50%、中间 60% 落在开区间内
            const int N = 20000;
            int max = 0, min = 0, above = 0, below = 0, atMid = 0, middle = 0, central20 = 0;
            float centralHalf = 0.253347f * sigma;   // ±0.253347σ 内应占总体的 20%
            for (int i = 0; i < N; i++)
            {
                float r = (i + 0.5f) / N;
                float m = RuneDatabase.RollValueMul(r);
                Assert.GreaterOrEqual(m, 0.90f - 1e-5f, "波动不应低于 −10%");
                Assert.LessOrEqual(m, 1.10f + 1e-5f, "波动不应高于 +10%");
                if (m >= 1.10f - 1e-5f) max++;
                else if (m <= 0.90f + 1e-5f) min++;
                else middle++;
                if (m > 1.00001f) above++;
                else if (m < 0.99999f) below++;
                else atMid++;
                if (Mathf.Abs(m - 1f) <= centralHalf + 1e-5f) central20++;
            }
            Assert.AreEqual(N * 0.20f, max, 3, "刷到最大值的概率应为 20%");
            Assert.AreEqual(N * 0.20f, min, 3, "刷到最小值的概率对称，也为 20%");
            Assert.AreEqual(N * 0.60f, middle, 3, "其余 60% 落在 (−10%, +10%) 开区间内");
            Assert.AreEqual(N * 0.50f, above, 3, "高于中间值概率 50%（含最大值）");
            Assert.AreEqual(N * 0.50f, below, 3, "低于中间值概率 50%（含最小值）");
            Assert.LessOrEqual(atMid, 4, "连续分布在中间值附近几乎不取到精确 1.0（仅浮点精度导致极少数点落在 1.0）");
            Assert.AreEqual(N, above + below + atMid);
            Assert.AreEqual(N * 0.20f, central20, N * 0.006f, "中间 ±0.253σ 段应占总体的 20%（正态分布特征）");

            // 对称性
            for (int i = 1; i < 20; i++)
            {
                float u = i / 20f;
                Assert.AreEqual(2f, RuneDatabase.RollValueMul(u) + RuneDatabase.RollValueMul(1f - u), 0.0003f, "分布应关于中间值对称");
            }

            // 波动范围文本（两位小数）——概率调整不改变区间
            RuneDef z = RuneDatabase.DefOf("zhuohen");
            Assert.AreEqual("+8.64% ~ +10.56%", RuneDatabase.ValueRangeText(z, (int)RuneRarity.Purple), "紫灼痕中间值 9.60%，±10% → 8.64% ~ 10.56%");
            Assert.AreEqual(8.64f, RuneDatabase.MinValueOf(z, (int)RuneRarity.Purple), 0.0001f);
            Assert.AreEqual(10.56f, RuneDatabase.MaxValueOf(z, (int)RuneRarity.Purple), 0.0001f);
            Assert.AreEqual("−0.17 秒 ~ −0.21 秒", RuneDatabase.ValueRangeText(RuneDatabase.DefOf("huiliu"), (int)RuneRarity.Purple),
                "紫回流 0.192 秒，±10% → 0.17 ~ 0.21 秒（两位小数）");
            Assert.AreEqual("14.80% ~ 18.08%", RuneDatabase.ValueRangeText(RuneDatabase.DefOf("lianji"), (int)RuneRarity.Blue),
                "蓝连击 16.44%，±10% → 14.80% ~ 18.08%");

            // 掉落：按 valueRoll 滚出实际数值；封顶 20% 区间（≥0.80）都取最大值
            RuneStone maxStone = RuneDatabase.RollStone(false, 0f, 0f, 0.85f);
            Assert.AreEqual(1.10f, maxStone.valueMul, 0.0001f, "0.85 ≥ 0.80 → 最大值 +10%");
            Assert.AreEqual(6.60f, RuneDatabase.StoneValue(maxStone), 0.0001f, "白灼痕最大值 6.00 × 1.10 = 6.60");
            Assert.AreEqual("+6.60%", RuneDatabase.StoneValueText(maxStone));
            Assert.AreEqual(5.40f, RuneDatabase.StoneValue(RuneDatabase.RollStone(false, 0f, 0f, 0.20f)), 0.0001f, "0.20 → 保底最小值 −10%");
            RuneStone minStone = RuneDatabase.RollStone(false, 0f, 0f, 0.10f);
            Assert.AreEqual(5.40f, RuneDatabase.StoneValue(minStone), 0.0001f, "白灼痕最小值 6.00 × 0.90 = 5.40");
            Assert.AreEqual("+5.40%", RuneDatabase.StoneValueText(minStone));
            RuneStone midStone = RuneDatabase.RollStone(false, 0f, 0f, 0.50f);
            Assert.AreEqual(6.00f, RuneDatabase.StoneValue(midStone), 0.0001f, "白灼痕中间值 6.00");
            Assert.AreEqual("+6.00%", RuneDatabase.StoneValueText(midStone));

            // 两位小数结算：紫回流 0.192 × 1.10 = 0.2112 → 0.21；× 0.90 = 0.1728 → 0.17
            Assert.AreEqual(0.21f, RuneDatabase.StoneValue(new RuneStone("huiliu", (int)RuneRarity.Purple, false, 1.10f)), 0.0001f);
            Assert.AreEqual(0.17f, RuneDatabase.StoneValue(new RuneStone("huiliu", (int)RuneRarity.Purple, false, 0.90f)), 0.0001f);

            // 装备效果按实际波动数值结算：2 颗满值紫灼痕 → 2 × 10.56% + 2 件 8% = 29.12%
            MetaProgress meta = new MetaProgress();
            meta.MarkCleared(LevelDatabase.IndexOf(0, 6));
            meta.AddStone(new RuneStone("zhuohen", (int)RuneRarity.Purple, true, 1.10f));
            meta.AddStone(new RuneStone("zhuohen", (int)RuneRarity.Purple, true, 1.10f));
            RuneLoadout lo = meta.BuildLoadout(1);
            Assert.AreEqual(0.1056f + 0.1056f * 0.7f + 0.08f, lo.DamageBonus, 0.0005f, "伤害加成按两颗符石各自的波动值结算，同种灼痕第 2 颗 ×0.7 递减");

            // 归一化：旧存档 valueMul = 0 → 中间值；越界倍率夹回 ±10%
            MetaProgress legacy = new MetaProgress();
            legacy.AddStone(new RuneStone("zhuohen", (int)RuneRarity.Purple, false, 0f));
            legacy.AddStone(new RuneStone("zhuohen", (int)RuneRarity.Purple, false, 5f));
            legacy.Normalize();
            Assert.AreEqual(1f, legacy.stones[0].valueMul, 0.0001f, "旧存档没有波动字段 → 中间值");
            Assert.AreEqual(1.10f, legacy.stones[1].valueMul, 0.0001f, "越界波动倍率应夹回 +10%");
            Assert.AreEqual(9.60f, RuneDatabase.StoneValue(legacy.stones[0]), 0.0001f);
            Assert.AreEqual(10.56f, RuneDatabase.StoneValue(legacy.stones[1]), 0.0001f);
        }

        // ==================================================================
        // 55. 符石仓库筛选：种类 × 稀有度可同时选中（AND），再次点击已选项只取消该项；选中符石可查看波动区间信息
        // ==================================================================
        [Test]
        public void RuneWarehouse_Filters_Combine_And_Toggle()
        {
            MetaProgress m = new MetaProgress();
            m.AddStone(new RuneStone("jiqu", (int)RuneRarity.White));       // 0 生存 · 白
            m.AddStone(new RuneStone("zhuohen", (int)RuneRarity.Purple));   // 1 攻击 · 紫
            m.AddStone(new RuneStone("lianji", (int)RuneRarity.Purple));    // 2 攻击 · 紫
            m.AddStone(new RuneStone("xunjie", (int)RuneRarity.Orange));    // 3 功能 · 橙
            m.AddStone(new RuneStone("lianji", (int)RuneRarity.Orange));    // 4 攻击 · 橙
            m.AddStone(new RuneStone("fengyu", (int)RuneRarity.Blue));      // 5 攻击（绑定弓箭）· 蓝

            // 同时选 攻击 + 紫：只显示 1、2
            List<int> both = m.FilterStoneIndices((int)RuneCategory.Attack, (int)RuneRarity.Purple, 0);
            Assert.AreEqual(2, both.Count, "攻击 + 紫 同时筛选应只剩 2 颗");
            Assert.AreEqual(1, both[0]);
            Assert.AreEqual(2, both[1]);

            // 只选种类 / 只选稀有度（绑定武器的风语归入攻击类，按攻击筛选也会出现）
            List<int> attackOnly = m.FilterStoneIndices((int)RuneCategory.Attack, -1, 0);
            Assert.AreEqual(4, attackOnly.Count, "只选攻击 → 4 颗（紫灼痕 / 紫连击 / 橙连击 / 蓝风语）");
            List<int> purpleOnly = m.FilterStoneIndices(-1, (int)RuneRarity.Purple, 0);
            Assert.AreEqual(2, purpleOnly.Count, "只选紫 → 2 颗");
            Assert.AreEqual(0, m.FilterStoneIndices((int)RuneCategory.Survival, (int)RuneRarity.Orange, 0).Count, "生存 + 橙 无结果");
            Assert.AreEqual(6, m.FilterStoneIndices(-1, -1, 0).Count, "都不选 → 全部 6 颗");

            // 再次点击已选中的种类 → 取消种类，不影响稀有度；反之亦然
            int cat = -1, rar = -1;
            cat = RuneDatabase.ToggleFilter(cat, (int)RuneCategory.Attack);
            rar = RuneDatabase.ToggleFilter(rar, (int)RuneRarity.Purple);
            Assert.AreEqual((int)RuneCategory.Attack, cat, "点击种类 → 选中攻击");
            Assert.AreEqual((int)RuneRarity.Purple, rar, "再点击稀有度 → 同时选中紫");
            Assert.AreEqual(2, m.FilterStoneIndices(cat, rar, 0).Count, "种类 + 稀有度同时生效");

            cat = RuneDatabase.ToggleFilter(cat, (int)RuneCategory.Attack);
            Assert.AreEqual(-1, cat, "再次点击攻击 → 取消种类筛选");
            Assert.AreEqual((int)RuneRarity.Purple, rar, "取消种类不应影响已选稀有度");
            Assert.AreEqual(2, m.FilterStoneIndices(cat, rar, 0).Count, "只剩稀有度紫 → 2 颗");

            rar = RuneDatabase.ToggleFilter(rar, (int)RuneRarity.Purple);
            Assert.AreEqual(-1, rar, "再次点击紫 → 取消稀有度筛选");
            Assert.AreEqual(6, m.FilterStoneIndices(cat, rar, 0).Count, "全部取消 → 恢复全部 6 颗");

            // 切换其它项 / 点「全部」
            cat = RuneDatabase.ToggleFilter(-1, (int)RuneCategory.Attack);
            cat = RuneDatabase.ToggleFilter(cat, (int)RuneCategory.Survival);
            Assert.AreEqual((int)RuneCategory.Survival, cat, "点另一个种类应直接切换过去");
            cat = RuneDatabase.ToggleFilter(cat, -1);
            Assert.AreEqual(-1, cat, "点「全部」应清空该筛选");
            rar = RuneDatabase.ToggleFilter((int)RuneRarity.Orange, -1);
            Assert.AreEqual(-1, rar, "稀有度点「全部」应清空");

            // 选中符石后详情所需信息：该种类 + 稀有度的波动范围、中间值、本次实际值（均两位小数）
            RuneStone pick = m.stones[1];
            RuneDef def = RuneDatabase.DefOf(pick.id);
            Assert.AreEqual("+8.64% ~ +10.56%", RuneDatabase.ValueRangeText(def, pick.RarityIndex), "选中紫灼痕时展示该稀有度波动范围");
            Assert.AreEqual("+9.60%", RuneDatabase.ValueText(def, pick.RarityIndex));
            Assert.AreEqual("+9.60%", RuneDatabase.StoneValueText(pick), "默认中间值符石的本次数值");
            Assert.IsTrue(RuneUtil.StoneLine(pick).EndsWith("+9.60%"), "列表行也应显示两位小数的实际数值");
        }

        // ==================================================================
        // 56. 栏位规则：初始只解锁 2 武器 / 2 法术，未解锁不可选；天赋「武器栏位」满级后容量 2 → 3
        // ==================================================================
        [Test]
        public void LoadoutRules_UnlockGating_AndTalentCapacity()
        {
            Assert.AreEqual(2, MetaProgress.LoadoutSize, "栏位基础容量 2");
            Assert.AreEqual(3, MetaProgress.MaxLoadoutSize, "栏位上限 3（满级 3 武器 + 3 法术）");
            MetaProgress m = new MetaProgress();
            Assert.AreEqual(2, m.LoadoutCapacity);
            CollectionAssert.AreEqual(new[] { 0, 1 }, m.GetWeaponLoadout(), "默认武器栏位：弓箭 + 火枪");
            CollectionAssert.AreEqual(new[] { 0, 1 }, m.GetSpellLoadout(), "默认法术栏位：火球 + 寒霜");
            Assert.IsTrue(m.LoadoutComplete);

            // 未解锁的武器 / 法术不能选
            Assert.IsFalse(m.ToggleWeaponLoadout(4), "未解锁的烟花炮不能选入栏位");
            Assert.IsFalse(m.ToggleSpellLoadout(2), "未解锁的磐岩不能选入栏位");
            CollectionAssert.AreEqual(new[] { 0, 1 }, m.GetWeaponLoadout());

            // 解锁后：满 2 个时点第三个 → 失败；取消一个 → 未就绪；加入新武器 → 就绪
            m.weaponUnlocked[4] = true;
            Assert.IsFalse(m.ToggleWeaponLoadout(4), "武器栏位已满 2 个，不能加第 3 把");
            Assert.IsTrue(m.ToggleWeaponLoadout(1));
            Assert.AreEqual(1, m.SelectedWeaponCount);
            Assert.IsFalse(m.LoadoutComplete, "任一栏位未选满时不应就绪");
            Assert.IsTrue(m.ToggleWeaponLoadout(4));
            Assert.IsTrue(m.LoadoutComplete);
            CollectionAssert.AreEqual(new[] { 0, 4 }, m.GetWeaponLoadout(), "武器可任意搭配：弓箭 + 烟花炮");
            Assert.IsFalse(m.ToggleWeaponLoadout(-1));
            Assert.IsFalse(m.ToggleWeaponLoadout(99));

            // 法术同样
            m.spellUnlocked[2] = true;
            m.spellUnlocked[3] = true;
            Assert.IsTrue(m.ToggleSpellLoadout(0));   // [1]
            Assert.IsTrue(m.ToggleSpellLoadout(2));   // [1, 2]
            Assert.IsFalse(m.ToggleSpellLoadout(3), "法术栏位已满 2 个，不能加第 3 个");
            CollectionAssert.AreEqual(new[] { 1, 2 }, m.GetSpellLoadout());
            Assert.IsTrue(m.ToggleSpellLoadout(1));   // [2]
            Assert.IsTrue(m.ToggleSpellLoadout(3));   // [2, 3]
            CollectionAssert.AreEqual(new[] { 2, 3 }, m.GetSpellLoadout(), "法术可任意搭配：磐岩 + 毒药");

            // 天赋「武器栏位」满级 → 容量 3：武器与法术都能选满 3 个
            m.weaponUnlocked[2] = true;
            m.weaponUnlocked[3] = true;
            m.talentPoints = 100;
            Assert.IsTrue(m.TryUpgradeTalent(TalentId.Loadout));
            Assert.AreEqual(3, m.LoadoutCapacity, "天赋满级后武器 / 法术栏位容量 3");
            Assert.AreEqual(3, m.WeaponRequiredCount, "已解锁 5 把武器时需选满 3 个");
            Assert.IsFalse(m.LoadoutComplete, "容量 3 后当前只选了 2 个 → 未就绪");
            Assert.IsTrue(m.ToggleWeaponLoadout(2));
            Assert.IsTrue(m.WeaponLoadoutComplete, "选满 3 把武器后就绪");
            Assert.IsFalse(m.ToggleWeaponLoadout(3), "容量 3 已满，不能加第 4 把");
            Assert.IsTrue(m.ToggleSpellLoadout(0));
            Assert.IsTrue(m.SpellLoadoutComplete, "选满 3 个法术后就绪");
            Assert.AreEqual(3, m.GetWeaponLoadout().Length);
            Assert.AreEqual(3, m.GetSpellLoadout().Length);

            // 脏数据 / 旧存档归一化：去重、越界忽略、未解锁过滤、不足用默认 / 已解锁项补齐
            MetaProgress d = new MetaProgress();
            d.weaponLoadout = new List<int> { 4, 4, 99, -1, 2, 1, 0 };
            CollectionAssert.AreEqual(new[] { 1, 0 }, d.GetWeaponLoadout(), "未解锁的 4 / 2 被过滤，只取前 2 个有效已解锁项");
            d.weaponLoadout = new List<int> { 99 };
            CollectionAssert.AreEqual(new[] { 0, 1 }, d.GetWeaponLoadout(), "全部非法 → 回落默认 2 个");
            d.weaponUnlocked[3] = true;
            d.weaponLoadout = new List<int> { 3 };
            CollectionAssert.AreEqual(new[] { 3, 0 }, d.GetWeaponLoadout(), "只有 1 个合法项 → 用默认项补齐到 2 个");
            d.spellLoadout = null;
            d.Normalize();
            CollectionAssert.AreEqual(new[] { 3, 0 }, d.GetWeaponLoadout());
            CollectionAssert.AreEqual(new[] { 0, 1 }, d.GetSpellLoadout(), "旧存档缺字段 → 默认 2 个法术");
        }

        // ==================================================================
        // 57. 新武器烟花炮：CD / 弹匣 / 装填与火炮相同，直线穿透范围伤害，满级被动灼烧参数
        // ==================================================================
        [Test]
        public void FireworkWeapon_Data_And_Codex()
        {
            Assert.AreEqual(5, WeaponDatabase.Guns.Length, "武器总数 4 → 5（新增烟花炮）");
            WeaponDef cannon = WeaponDatabase.Guns[2];
            WeaponDef fw = WeaponDatabase.Guns[4];
            Assert.AreEqual("firework", fw.id);
            Assert.AreEqual("烟花炮", fw.displayName);
            Assert.AreEqual(ProjectileKind.Firework, fw.kind);
            Assert.AreEqual(cannon.fireInterval, fw.fireInterval, 0.0001f, "CD（射击间隔）与火炮相同 0.85 秒");
            Assert.AreEqual(cannon.magSize, fw.magSize, "弹匣与火炮相同 2 发");
            Assert.AreEqual(cannon.reloadTime, fw.reloadTime, 0.0001f, "整匣装填时间与火炮相同");
            Assert.AreEqual(cannon.reloadDelay, fw.reloadDelay, 0.0001f, "停火自动装填延迟与火炮相同");
            Assert.AreEqual(0f, fw.spreadDeg, 0.0001f, "直线攻击：无散布");
            Assert.Greater(fw.splashRadius, 0f, "终点爆炸应有范围伤害半径");
            Assert.Greater(fw.damage, 0f);
            Assert.AreEqual(0.5f, Projectile.FireworkDamageMul, 0.0001f, "路径伤害与爆炸伤害均为基础伤害的一半");
            Assert.AreEqual(0.10f, Projectile.FireworkPierceDecay, 0.0001f, "v5.3：每穿透 1 个敌人伤害 −10%");
            Assert.AreEqual(0.30f, Projectile.FireworkPierceMinMul, 0.0001f, "v5.5：最低保留初始伤害的 30%（原 50%）");
            Assert.AreEqual(0.05f, Enemy.FireworkBurnMaxHpPerSec, 0.0001f, "满级被动灼烧：每秒 5% 最大生命");
            Assert.AreEqual(3f, Enemy.FireworkBurnDuration, 0.0001f, "灼烧持续 3 秒");

            Assert.AreEqual(5, CodexDatabase.Weapons.Length, "图鉴应包含烟花炮");
            CodexEntry fx = CodexDatabase.Weapons[4];
            Assert.AreEqual("烟花炮", fx.name);
            Assert.IsTrue(fx.summary.Contains("穿透"));
            bool mentionBurn = false, mentionTraverse = false, mentionDecay = false;
            foreach (string line in fx.stats)
            {
                if (line.Contains("灼烧")) mentionBurn = true;
                if (line.Contains("遍历")) mentionTraverse = true;
                if (line.Contains("穿透衰减") && line.Contains("10%") && line.Contains("30%")) mentionDecay = true;
            }
            Assert.IsTrue(mentionBurn, "烟花炮图鉴应说明满级被动灼烧");
            Assert.IsTrue(mentionDecay, "烟花炮图鉴应说明穿透衰减：每穿透 1 个敌人 −10%，最低保留初始伤害的 30%");
            Assert.IsTrue(mentionTraverse, "烟花炮图鉴应说明命中后遍历剩余弹道决定是否立刻爆炸");
            Assert.IsTrue(fx.summary.Contains("遍历"), "烟花炮图鉴摘要应说明遍历弹道");
            Assert.IsTrue(fx.summary.Contains("10%") && fx.summary.Contains("30%"), "图鉴摘要应说明穿透衰减与 30% 下限");
            Assert.IsFalse(fx.summary.Contains("各受一次 22 点伤害"), "图鉴摘要不再声称每个敌人固定 22 点伤害");
        }

        // ==================================================================
        // 58. 战前准备阶段：武器 / 法术各选 2 个后才能开始；对局按所选 2+2 栏位生效；取消返回来源界面
        // ==================================================================
        [UnityTest]
        public IEnumerator PreparePhase_SelectTwoWeaponsAndSpells_ThenStartOrCancel()
        {
            yield return Boot();
            MetaProgress meta = _gm.Meta;
            Assert.AreEqual(GameState.Hub, _gm.State);

            // 营地选关 → 准备阶段（不直接生成玩家 / 关卡）
            _gm.RequestLevel(0);
            yield return null;
            Assert.AreEqual(GameState.Prepare, _gm.State, "点击关卡应先进入战前准备");
            Assert.AreEqual(GameMode.Campaign, _gm.PendingMode);
            Assert.AreEqual(0, _gm.PendingLevelIndex);
            Assert.AreEqual(GameState.Hub, _gm.PrepReturnState);
            Assert.IsNull(PlayerController.Instance, "准备阶段不应生成玩家");
            Assert.AreEqual(2, meta.SelectedWeaponCount);
            Assert.AreEqual(2, meta.SelectedSpellCount);
            Assert.IsTrue(_gm.PrepReady);

            // 武器：满 2 个无法加第 3 把；取消火枪 → 未就绪 → 改选烟花炮
            Assert.IsFalse(_gm.TogglePrepWeapon(4), "已选 2 把时不能直接加第三把");
            Assert.IsTrue(_gm.TogglePrepWeapon(1));
            Assert.AreEqual(1, meta.SelectedWeaponCount);
            Assert.IsFalse(_gm.PrepReady, "任意栏位不足 2 个时不能开始");
            _gm.ConfirmPrepare();
            yield return null;
            Assert.AreEqual(GameState.Prepare, _gm.State, "未选满 2+2 时开始战斗应无效");
            Assert.IsNull(PlayerController.Instance);
            Assert.IsTrue(_gm.TogglePrepWeapon(4));
            CollectionAssert.AreEqual(new[] { 0, 4 }, meta.GetWeaponLoadout(), "武器搭配：弓箭 + 烟花炮");

            // 法术：默认 [0,1] → 取消火球 → [1] → 加磐岩 → [1,2] → 取消寒霜 → [2] → 加毒药 → [2,3]
            Assert.IsTrue(_gm.TogglePrepSpell(0));
            Assert.IsTrue(_gm.TogglePrepSpell(2));
            Assert.IsFalse(_gm.TogglePrepSpell(3), "法术栏位已满 2 个");
            Assert.IsTrue(_gm.TogglePrepSpell(1));
            Assert.IsTrue(_gm.TogglePrepSpell(3));
            CollectionAssert.AreEqual(new[] { 2, 3 }, meta.GetSpellLoadout(), "法术搭配：磐岩 + 毒药");
            Assert.IsTrue(_gm.PrepReady);
            yield return null;

            // 选择已保存
            MetaProgress saved = SaveSystem.Load();
            CollectionAssert.AreEqual(new[] { 0, 4 }, saved.GetWeaponLoadout(), "武器栏位选择应写入存档");
            CollectionAssert.AreEqual(new[] { 2, 3 }, saved.GetSpellLoadout(), "法术栏位选择应写入存档");

            // 开始战斗 → 对局只有所选 2 把武器 + 2 个法术
            _gm.ConfirmPrepare();
            yield return null;
            Assert.AreEqual(GameState.Playing, _gm.State, "确认后进入战斗");
            Assert.AreEqual(0, _gm.CurrentLevelIndex);
            PlayerShooter shooter = PlayerShooter.Instance;
            Assert.IsNotNull(shooter);
            Assert.AreEqual(2, shooter.GunCount, "对局武器栏位只有 2 个");
            Assert.AreEqual(0, shooter.GetGunId(0));
            Assert.AreEqual(4, shooter.GetGunId(1));
            Assert.AreEqual(0, shooter.CurrentGunIndex, "默认选中第 1 个武器栏位");
            Assert.IsNull(shooter.GetGun(2), "第 3 个武器栏位不存在");
            shooter.SelectSlot(1);
            Assert.AreEqual(4, shooter.CurrentGunIndex);
            Assert.AreEqual(ProjectileKind.Firework, shooter.CurrentGun.Def.kind, "第 2 栏位是烟花炮");

            SpellCaster caster = SpellCaster.Instance;
            Assert.AreEqual(2, caster.SlotCount, "对局法术栏位只有 2 个");
            Assert.AreEqual(2, caster.GetSpellId(0));
            Assert.AreEqual(3, caster.GetSpellId(1));
            Assert.AreEqual(SpellId.Rock, caster.Current.id);
            caster.Cycle();
            Assert.AreEqual(SpellId.Poison, caster.Current.id, "Q 只在已选 2 个法术间轮换");
            caster.Cycle();
            Assert.AreEqual(SpellId.Rock, caster.Current.id, "再轮换回到第 1 个已选法术");

            // 返回主界面后：高分 / 生存 / 竞速入口也先进入准备，取消回到各自来源界面
            _gm.EnterMainMenu();
            yield return null;
            _gm.RequestHighScore();
            yield return null;
            Assert.AreEqual(GameState.Prepare, _gm.State);
            Assert.AreEqual(GameMode.HighScore, _gm.PendingMode);
            Assert.AreEqual(GameState.MainMenu, _gm.PrepReturnState);
            _gm.CancelPrepare();
            yield return null;
            Assert.AreEqual(GameState.MainMenu, _gm.State, "准备界面取消应回到主界面");

            _gm.RequestSurvival();
            yield return null;
            Assert.AreEqual(GameState.Prepare, _gm.State);
            Assert.AreEqual(GameMode.Survival, _gm.PendingMode);
            _gm.CancelPrepare();
            yield return null;

            _gm.OpenRaceSelect();
            yield return null;
            _gm.RequestRace(0);
            yield return null;
            Assert.AreEqual(GameState.Prepare, _gm.State);
            Assert.AreEqual(GameMode.Race, _gm.PendingMode);
            Assert.AreEqual(GameState.RaceSelect, _gm.PrepReturnState);
            _gm.CancelPrepare();
            yield return null;
            Assert.AreEqual(GameState.RaceSelect, _gm.State, "从竞速选关进入准备，取消应回到竞速选关");
        }

        // ==================================================================
        // 59. 烟花炮：直线穿透 + 路径范围伤害；实时遍历弹道，前方无敌人时立刻爆炸；路径与爆炸伤害均减半
        // ==================================================================
        private static Enemy PinShooter(Vector2 center, float hp)
        {
            Enemy e = Enemy.Spawn(EnemyKind.Shooter, new Vector2(center.x, 0f));
            e.Health.Init(hp);
            Rigidbody2D rb = e.GetComponent<Rigidbody2D>();
            rb.bodyType = RigidbodyType2D.Kinematic;
            rb.constraints = RigidbodyConstraints2D.FreezeAll;   // v5.3：冻结位置，射手不会因追击玩家而漂移
            rb.SetVelocity(Vector2.zero);
            e.transform.position = new Vector3(center.x, center.y, 0f);
            return e;
        }

        // ==================================================================
        // 59. 烟花炮：路径命中的范围伤害 = 基础伤害的 50%；命中后遍历剩余弹道，前方有敌人继续穿透，前方无敌人立刻原地爆炸（爆炸伤害同样 50%）
        // ==================================================================
        [UnityTest]
        public IEnumerator Firework_PathHalfDamage_Traverses_AndExplodesWhenNoEnemyAhead()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            Enemy.DestroyAll();
            yield return null;
            MovePlayerAway(10f);   // v5.3：玩家站在射手附近，避免木桩射手因追击玩家而移动
            yield return null;

            WeaponDef fw = WeaponDatabase.Guns[4];
            float range = fw.projectileSpeed * fw.lifetime;
            float dmg = fw.damage * Projectile.FireworkDamageMul;
            Vector2 origin = new Vector2(6f, 0.6f);

            // 路径 y=0.6 沿 +x：e1、e2 在弹道走廊内；side 在 e1 的路径命中范围（1.8 格）内但不在走廊；
            // nearEnd 在 e2 前方 1 格、垂直 2.0 格：不在路径走廊，但在「前方无敌人立刻爆炸」的 2.25 格爆炸范围内
            Enemy e1 = PinShooter(new Vector2(origin.x + 5f, 0.6f), 300f);
            Enemy e2 = PinShooter(new Vector2(origin.x + 10f, 0.6f), 300f);
            Enemy side = PinShooter(new Vector2(origin.x + 5f, 2.1f), 300f);
            Enemy nearEnd = PinShooter(new Vector2(origin.x + 10f, 3.2f), 300f);
            Enemy bystander = PinShooter(new Vector2(origin.x + 5f, 5.5f), 300f);
            yield return null;
            Assert.Greater(e1.transform.position.y, 0.55f);
            Assert.Greater(side.transform.position.y, 2.0f);

            Projectile p = Projectile.Launch(fw, origin, Vector2.right, false, 1f,
                false, false, null, 1f, 1f, false, false, false, false);
            Assert.IsTrue(p.IsFirework);
            Assert.AreEqual(range, p.FireworkTotalRange, 0.01f, "射程恢复为 弹速 × 存活时间 = 25.2 格");
            Assert.AreEqual(dmg, 22f, 0.001f, "路径 / 爆炸伤害均为基础伤害 44 的 50% = 22");

            // 飞行 0.4 秒（7.2 格）：已命中 e1 一次（第 1 个被穿透的敌人 → 初始伤害 22）；前方还有 e2 → 继续穿透
            yield return new WaitForSeconds(0.4f);
            Assert.IsTrue(p != null, "命中 e1 后前方仍有 e2：继续穿透飞行，不提前爆炸");
            Assert.AreEqual(1, p.FireworkHitCount, "路径命中次数 1");
            Assert.AreEqual(1, p.FireworkBlastCount, "路径命中的范围爆炸 1 次");
            Assert.AreEqual(300f - dmg, e1.Health.currentHp, 0.05f, "路径命中的 e1 受初始伤害 22（尚未衰减）");
            Assert.AreEqual(300f - dmg, side.Health.currentHp, 0.05f, "e1 路径命中的 1.8 格范围爆炸波及 side，同样受 22");
            Assert.AreEqual(300f, e2.Health.currentHp, 0.05f, "e2 尚未命中");
            Assert.AreEqual(300f, nearEnd.Health.currentHp, 0.05f, "尚未到达 e2，提前爆炸未发生");

            // 继续飞行：命中 e2 后前方弹道已无未命中敌人 → 立刻在 e2 附近原地爆炸，不等飞到射程终点
            // v5.3：穿透伤害逐级削减（e2 是第 2 个被穿透的敌人 → 22 × 0.9 = 19.8）；爆炸伤害不变（nearEnd 仍吃 22）
            float dmg2 = dmg * Projectile.FireworkPenetrationMul(1);
            yield return new WaitForSeconds(0.6f);
            Assert.IsTrue(p == null, "命中 e2 后前方无敌人：立刻原地爆炸并销毁（0.6 秒内远早于 1.4 秒射程终点）");
            Assert.AreEqual(300f - dmg2, e2.Health.currentHp, 0.05f, "第 2 个路径目标只受穿透削减后的 22 × 0.9 = 19.8");
            Assert.AreEqual(300f - dmg, nearEnd.Health.currentHp, 0.05f, "提前爆炸伤害不变（仍为 22，不吃穿透削减）：nearEnd 只被提前爆炸命中（范围 ×1.25 = 2.25 格，位于 e2 路径范围 1.8 之外）");
            Assert.AreEqual(300f, bystander.Health.currentHp, 0.05f, "不在弹道与爆炸范围内的敌人不受伤");
        }

        // ==================================================================
        // 60. 烟花炮：命中路径敌人后若前方无敌人立刻原地爆炸；整条弹道未命中任何敌人时飞到射程终点爆炸
        // ==================================================================
        [UnityTest]
        public IEnumerator Firework_ExplodesRightAfterLastPathHit_OrAtMaxRangeWhenNoHit()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            Enemy.DestroyAll();
            yield return null;
            MovePlayerAway(8f);    // v5.3：玩家站在射手附近（lone 距玩家 3 格、sideEnd 在盲区内），避免木桩射手因追击玩家而移动
            yield return null;
            WeaponDef fw = WeaponDatabase.Guns[4];
            float range = fw.projectileSpeed * fw.lifetime;
            float dmg = fw.damage * Projectile.FireworkDamageMul;
            Vector2 origin = new Vector2(6f, 0.6f);

            // A) 路径上只有一个敌人 lone：命中后前方无敌人 → 立刻原地爆炸（0.8 秒内销毁，远早于 1.4 秒射程终点）
            //    sideEnd 在 lone 旁 2.0 格（路径范围 1.8 之外、提前爆炸 2.25 之内）→ 只吃提前爆炸的 11
            //    farTarget 在射程终点附近 → 不受伤，证明没有飞到终点
            Enemy lone = PinShooter(new Vector2(origin.x + 5f, 0.6f), 300f);
            Enemy sideEnd = PinShooter(new Vector2(origin.x + 5f, 2.6f), 300f);
            Enemy farTarget = PinShooter(new Vector2(origin.x + range, 2.6f), 300f);
            yield return null;
            Projectile one = Projectile.Launch(fw, origin, Vector2.right, false, 1f,
                false, false, null, 1f, 1f, false, false, false, false);
            yield return new WaitForSeconds(0.8f);
            Assert.IsTrue(one == null, "命中最后一个敌人后前方无敌人：立刻原地爆炸，不飞到射程终点");
            Assert.AreEqual(300f - dmg, lone.Health.currentHp, 0.05f, "lone 只受一次路径伤害 22，不会在爆炸中二次结算");
            // sideEnd 与 lone 垂直相距 2.6 格：碰撞体半高 0.55 → 距 lone 中心 2.05 格内，会被 lone 的路径范围爆炸（半径 1.8）同时命中，吃初始伤害 22
            Assert.AreEqual(300f - dmg, sideEnd.Health.currentHp, 0.05f, "路径爆炸范围内的 sideEnd 与 lone 同时吃初始伤害 22，不会在提前爆炸中二次结算");
            Assert.AreEqual(300f, farTarget.Health.currentHp, 0.05f, "未飞到射程终点：终点附近目标不受伤");

            // B) 前方没有任何敌人：一路飞到射程终点（25.2 格）才原地爆炸
            Enemy.DestroyAll();
            yield return null;
            Enemy endTarget = PinShooter(new Vector2(origin.x + range, 2.6f), 300f);
            yield return null;
            Projectile empty = Projectile.Launch(fw, origin, Vector2.right, false, 1f,
                false, false, null, 1f, 1f, false, false, false, false);
            float flight = range / fw.projectileSpeed;
            yield return new WaitForSeconds(flight * 0.6f);
            Assert.IsTrue(empty != null, "未命中任何敌人：飞到射程终点前弹体仍存在");
            Assert.AreEqual(300f, endTarget.Health.currentHp, 0.05f, "到达射程终点前不爆炸");
            yield return new WaitForSeconds(flight * 0.5f + 0.2f);
            Assert.IsTrue(empty == null, "飞到射程终点后爆炸并销毁");
            Assert.AreEqual(300f - dmg, endTarget.Health.currentHp, 0.05f, "射程终点爆炸造成 11（基础 22 的一半）");
        }

        // ==================================================================
        // 61. 烟花炮满级被动：路径命中 / 爆炸命中的敌人被灼烧，每秒造成最大生命 5% 的伤害，持续 3 秒
        // ==================================================================
        [UnityTest]
        public IEnumerator Firework_MaxPassive_BurnsHitEnemy_PercentMaxHpPerSecond()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            Enemy.DestroyAll();
            yield return null;
            MovePlayerAway(8f);   // v5.3：玩家站在目标射手附近（距目标 3 格，盲区内不开火也不追击）
            yield return null;
            WeaponDef fw = WeaponDatabase.Guns[4];
            float dmg = fw.damage * Projectile.FireworkDamageMul;
            Vector2 origin = new Vector2(6f, 0.6f);

            Enemy target = PinShooter(new Vector2(origin.x + 5f, 0.6f), 1000f);
            yield return null;
            Projectile.Launch(fw, origin, Vector2.right, false, 1f,
                false, false, null, 1f, 1f, false, false, false, true);   // 最后一项 = 满级被动灼烧
            yield return new WaitForSeconds(0.4f);   // 飞行 5 格约 0.28 秒命中；0.5 秒前灼烧尚未跳第一跳
            Assert.AreEqual(1000f - dmg, target.Health.currentHp, 0.5f, "路径命中先造成 11（爆炸伤害的一半）");
            Assert.IsTrue(target.IsBurning, "满级被动：命中的敌人应被灼烧");
            Assert.AreEqual(0.05f, target.BurnMaxHpPerSec, 0.0001f, "每秒灼烧 = 最大生命 5%");
            yield return new WaitForSeconds(3.30f);
            // 3 秒 × 每秒 5% × 1000 = 150 灼烧（每 0.5 秒 25，共 6 跳）；路径 11 + 灼烧 150
            Assert.AreEqual(1000f - dmg - 150f, target.Health.currentHp, 1.0f, "3 秒灼烧共造成最大生命 15% 的伤害（1000 → 150）");
            Assert.IsFalse(target.IsBurning, "3 秒后灼烧结束");
        }

        // ==================================================================
        // 67. 符石入口调整：主界面符石仓库（查看 / 分解）、战前准备镶嵌 / 卸下（默认沿用上次结果并立即写档）、营地不再处理符石
        // ==================================================================
        [UnityTest]
        public IEnumerator RuneLocations_MainMenuWarehouse_PrepareEmbed_AndHubRemoved()
        {
            yield return Boot();
            MetaProgress meta = _gm.Meta;
            Assert.AreEqual(GameState.Hub, _gm.State);

            // 1) 主界面 → 符石仓库：独立状态，可查看与分解，返回主菜单
            _gm.EnterMainMenu();
            yield return null;
            Assert.AreEqual(GameState.MainMenu, _gm.State);
            _gm.OpenRuneWarehouse();
            yield return null;
            Assert.AreEqual(GameState.RuneWarehouse, _gm.State, "主界面应能打开符石仓库");
            Assert.IsNull(PlayerController.Instance, "符石仓库不应生成玩家 / 关卡");

            meta.AddStone(new RuneStone("jiqu", (int)RuneRarity.White));
            meta.AddStone(new RuneStone("jiqu", (int)RuneRarity.Green));
            meta.AddStone(new RuneStone("zhuohen", (int)RuneRarity.Purple));
            meta.AddStone(new RuneStone("lianji", (int)RuneRarity.Orange));
            int g1 = _gm.SalvageBasicStones();
            Assert.AreEqual(2 + 4, g1, "主界面符石仓库可一键分解未镶嵌的白 / 绿符石");
            Assert.AreEqual(2, meta.stones.Count, "白 / 绿分解后只剩紫灼痕与橙连击");
            HashSet<RuneStone> pickOrange = new HashSet<RuneStone> { meta.stones[1] };
            int g2 = _gm.SalvageRareStones(pickOrange);
            Assert.AreEqual(32, g2, "主界面符石仓库可选中分解紫 / 橙符石");
            Assert.AreEqual(1, meta.stones.Count);
            Assert.AreEqual("zhuohen", meta.stones[0].id, "未选中的紫灼痕应保留");

            _gm.EnterMainMenu();
            yield return null;
            Assert.AreEqual(GameState.MainMenu, _gm.State, "符石仓库返回应回到主界面");

            // 2) 营地不再处理符石：非准备阶段不能镶嵌
            _gm.EnterHub();
            yield return null;
            Assert.IsFalse(_gm.TogglePrepStone(0), "非准备阶段（营地 / 主界面）不能镶嵌符石");
            Assert.AreEqual(0, meta.EquippedCount, "营地不再提供符石镶嵌");

            // 3) 准备界面：默认显示当前存档的已镶嵌符石（即上一次修改后的结果）；支持镶嵌 / 卸下并立即写档
            meta.AddStone(new RuneStone("lianji", (int)RuneRarity.Purple));
            _gm.RequestLevel(0);
            yield return null;
            Assert.AreEqual(GameState.Prepare, _gm.State);
            Assert.AreEqual(0, meta.EquippedCount, "初始默认显示 0 颗已镶嵌");
            Assert.IsTrue(_gm.TogglePrepStone(0), "准备界面可镶嵌第一颗符石");
            Assert.IsTrue(_gm.TogglePrepStone(1), "准备界面可继续镶嵌第二颗符石");
            Assert.AreEqual(2, meta.EquippedCount);
            Assert.IsTrue(meta.stones[0].equipped && meta.stones[1].equipped);

            MetaProgress saved = SaveSystem.Load();
            Assert.AreEqual(2, saved.EquippedCount, "准备界面的镶嵌结果应立即写入存档");
            Assert.IsTrue(saved.stones[0].equipped && saved.stones[1].equipped, "重新读档仍保留已镶嵌（下次准备默认显示）");

            // 再次点击 = 卸下；重镶恢复
            Assert.IsTrue(_gm.TogglePrepStone(0), "再次点击可卸下已镶嵌符石");
            Assert.AreEqual(1, meta.EquippedCount);
            Assert.IsTrue(_gm.TogglePrepStone(0));
            Assert.AreEqual(2, meta.EquippedCount);

            // 槽位上限：开局 3 槽，第 4 颗拒绝
            meta.AddStone(new RuneStone("jiqu", (int)RuneRarity.Blue));
            meta.AddStone(new RuneStone("jiqu", (int)RuneRarity.Blue));
            Assert.IsTrue(_gm.TogglePrepStone(2), "3 个基础槽位可镶嵌第 3 颗");
            Assert.IsFalse(_gm.TogglePrepStone(3), "3 槽已满时第 4 颗不能镶嵌");
            Assert.IsTrue(_gm.TogglePrepStone(2), "卸下第 3 颗，回到 2 颗紫攻击符石");
            Assert.AreEqual(2, meta.EquippedCount);

            // 4) 确认开始 → 对局按准备界面镶嵌的 2 颗紫攻击符石触发攻击 2 件套
            _gm.ConfirmPrepare();
            yield return null;
            Assert.AreEqual(GameState.Playing, _gm.State);
            RuneRuntime rr = RuneRuntime.Instance;
            Assert.IsNotNull(rr);
            Assert.AreEqual(2, rr.Loadout.Count(RuneCategory.Attack), "对局按准备界面镶嵌的 2 颗紫攻击符石计件");
            Assert.IsTrue(rr.Loadout.Set2(RuneCategory.Attack), "紫+ 同类 2 件触发攻击 2 件套");
            Assert.AreEqual(0.096f + 0.08f, rr.Loadout.DamageBonus, 0.0005f, "紫灼痕 9.6% + 攻击 2 件 8%");
            Assert.AreEqual(0.192f, rr.Loadout.ExtraHitChance, 0.0005f, "紫连击 19.2%（同类混搭同样计入攻击类件数）");
        }

        // ==================================================================
        // 68. 首领贴边召唤分身：分身必须收在边界挡板内侧并错开排布；烟花炮击杀全部分身后本体恢复可选中
        // ==================================================================
        [UnityTest]
        public IEnumerator Boss_Clones_NearArenaEdge_SpawnInsideWalls_AndFireworkKillReveals()
        {
            yield return Boot();
            int levelIndex = LevelDatabase.IndexOf(2, 6);   // 3-7：3 个分身，竞技场宽 46
            _gm.StartLevel(levelIndex);
            yield return null;
            Enemy boss = Enemy.Boss;
            Assert.IsNotNull(boss);
            LevelDef def = LevelDatabase.Levels[levelIndex];
            const float halfW = 1.3f;                        // Boss / 分身宽 2.6
            float minX = halfW, maxX = def.width - halfW;
            Rigidbody2D rb = boss.GetComponent<Rigidbody2D>();

            // 1) 首领贴近左边界时立刻进入召唤分身
            boss.transform.position = new Vector3(1.35f, boss.transform.position.y, 0f);
            rb.SetVelocity(Vector2.zero);
            SetPrivateField(boss, "_bossActionStep", 5);
            SetPrivateField(boss, "_bossAtkCd", 0f);
            float wait = 0f;
            while (!boss.IsUntargetable && wait < 1.5f) { wait += Time.deltaTime; yield return null; }
            Assert.IsTrue(boss.IsUntargetable, "首领应进入分身阶段");
            Assert.AreEqual(3, boss.ActiveCloneCount, "3-7 应召出 3 个分身");

            List<Enemy> clones = new List<Enemy>();
            for (int i = 0; i < Enemy.All.Count; i++)
                if (Enemy.All[i] != null && Enemy.All[i].IsClone) clones.Add(Enemy.All[i]);
            Assert.AreEqual(3, clones.Count, "场上应有 3 个分身");
            foreach (Enemy c in clones)
            {
                float x = c.transform.position.x;
                Assert.GreaterOrEqual(x, minX - 0.01f, "贴左边界召唤的分身不能刷到边界挡板外（x=" + x.ToString("0.00") + "）");
                Assert.LessOrEqual(x, maxX + 0.01f, "分身必须位于竞技场内（x=" + x.ToString("0.00") + "）");
            }
            clones.Sort((a, b) => a.transform.position.x.CompareTo(b.transform.position.x));
            Assert.Greater(clones[1].transform.position.x - clones[0].transform.position.x, 1.0f, "分身之间应错开排布，不能叠在同一点");
            Assert.Greater(clones[2].transform.position.x - clones[1].transform.position.x, 1.0f, "分身之间应错开排布，不能叠在同一点");

            // 2) 用烟花炮范围伤害逐个击杀全部分身 → 本体必须恢复可选中
            for (int i = 0; i < clones.Count; i++)
            {
                Enemy c = clones[i];
                if (c == null || !c.IsAlive) continue;
                Projectile.DealFireworkBlast(c.Center, 1.8f, 99999f, false, null);
                yield return null;
            }
            Assert.AreEqual(0, boss.ActiveCloneCount, "烟花炮击杀全部分身后存活分身应为 0");
            Assert.IsFalse(boss.IsUntargetable, "全部分身被烟花炮击杀后本体应恢复可选中");
            float hpBefore = boss.Health.currentHp;
            boss.TakeDamage(10f, DamageSource.Gun, 0f);
            Assert.Less(boss.Health.currentHp, hpBefore, "本体现身后应能正常受伤");

            // 3) 首领贴近右边界再召唤一次：分身同样必须收在右侧挡板内侧
            boss.transform.position = new Vector3(def.width - 1.35f, boss.transform.position.y, 0f);
            rb.SetVelocity(Vector2.zero);
            SetPrivateField(boss, "_bossActionStep", 5);
            SetPrivateField(boss, "_bossAtkCd", 0f);
            wait = 0f;
            while (!boss.IsUntargetable && wait < 1.5f) { wait += Time.deltaTime; yield return null; }
            Assert.IsTrue(boss.IsUntargetable, "首领应再次进入分身阶段");
            int cloneCount = 0;
            for (int i = 0; i < Enemy.All.Count; i++)
            {
                Enemy c = Enemy.All[i];
                if (c == null || !c.IsClone) continue;
                cloneCount++;
                float x = c.transform.position.x;
                Assert.GreaterOrEqual(x, minX - 0.01f, "贴右边界的分身不能刷到左挡板外（x=" + x.ToString("0.00") + "）");
                Assert.LessOrEqual(x, maxX + 0.01f, "贴右边界召唤的分身不能刷到右侧挡板外（x=" + x.ToString("0.00") + "）");
            }
            Assert.AreEqual(3, cloneCount, "右边界同样应召出 3 个分身");

            // 烟花炮清场后本体再次现身
            for (int i = Enemy.All.Count - 1; i >= 0; i--)
            {
                Enemy c = Enemy.All[i];
                if (c != null && c.IsClone) Projectile.DealFireworkBlast(c.Center, 1.8f, 99999f, false, null);
            }
            yield return null;
            Assert.IsFalse(boss.IsUntargetable, "右边界全部分身被击杀后本体应恢复可选中");
        }

        // ==================================================================
        // 69. 推进关遭遇战区：进入锁镜头、无屏幕中间空气墙；按高峰/低谷节奏整波刷出，名册刷完并清空后放行
        // ==================================================================
        [UnityTest]
        public IEnumerator AdvanceEncounter_LocksCamera_ClampsPlayer_SpawnsBursts_AndReleases()
        {
            yield return Boot();
            _gm.StartLevel(0);
            yield return null;
            PlayerController p = PlayerController.Instance;
            LevelDef def = LevelDatabase.Levels[0];
            ZoneSpec zone = def.zones[0];
            Assert.Greater(zone.TotalCount, 10, "v5.2：战区 1 名册 11 只以上");

            // 走到第一个战区触发点：进入高峰第一波（v5.0：整波排队后错开出场，不再同一帧全部刷出）
            MovePlayerAway(zone.triggerX + 0.2f);
            yield return null;
            Assert.IsTrue(_gm.Level.EncounterActive, "进入战区应触发遭遇战");
            Assert.AreEqual(zone.lockX, _gm.Level.EncounterLockX, 0.01f);
            int firstBurst = _gm.Level.LastBurstSize;
            Assert.GreaterOrEqual(firstBurst, LevelManager.PeakBurstMin, "进场第一波处于高峰，一波 4 只以上");
            Assert.LessOrEqual(Enemy.All.Count, 1, "进入战区瞬间最多出现 1 只，其余敌人应错开出场");
            Assert.AreEqual(firstBurst, Enemy.All.Count + _gm.Level.PendingSpawnQueueCount, "整波数量 = 已出场 + 错开队列");
            float burstDeadline = Time.time + 3f;
            while (_gm.Level.PendingSpawnQueueCount > 0 && Time.time < burstDeadline)
            {
                p.Health.Heal(100f);
                yield return null;
            }
            Assert.AreEqual(firstBurst, _gm.Level.SpawnedTotal, "延迟结束后第一波全部出场");
            Assert.AreEqual(firstBurst, Enemy.All.Count, "第一波应逐只出场完毕（不是同一帧全部刷出）");

            // 不再在屏幕中间设空气墙：玩家可以一直走到镜头最右缘（屏幕边缘），但不能越过战区右边界
            MovePlayerAway(zone.lockX + 4f);
            yield return null;
            yield return null;
            Assert.LessOrEqual(p.transform.position.x, zone.lockX - 0.3f, "遭遇战期间玩家不能越过战区右边界");
            Assert.Greater(p.transform.position.x, zone.lockX - 1.2f, "屏幕中间不应再有空气墙：玩家能走到镜头右缘");
            Assert.IsTrue(_gm.Level.EncounterActive, "还没清怪时战区保持锁定");

            // 镜头右边界被锁在 lockX
            Camera cam = Camera.main;
            float camRight = cam.transform.position.x + cam.orthographicSize * cam.aspect;
            Assert.LessOrEqual(camRight, zone.lockX + 0.05f, "镜头右边界应锁在战区右边界");

            // 持续清怪直到名册全部刷出并清空 → 放行
            float deadline = Time.time + 28f;
            while (Time.time < deadline && _gm.Level.EncounterActive)
            {
                p.Health.Heal(100f);
                if (Enemy.All.Count > 0)
                {
                    Enemy.DestroyAll();
                    yield return null;
                }
                yield return new WaitForSeconds(0.1f);
            }
            Assert.IsFalse(_gm.Level.EncounterActive, "名册全部刷出并清空后应放行");
            Assert.AreEqual(zone.TotalCount, _gm.Level.SpawnedTotal, "本战区名册全部刷出");
            Assert.Greater(_gm.Level.SpawnBurstCount, 1, "应按高峰/低谷分多波整波刷出");

            // 放行后可以继续前进越过原战区右边界
            MovePlayerAway(zone.lockX + 2f);
            yield return null;
            yield return null;
            Assert.Greater(p.transform.position.x, zone.lockX + 1.5f, "放行后玩家可以越过战区右边界继续推进");
        }

        private static float SustainedDps(WeaponDef w, float perHit)
        {
            if (w.noReload) return perHit / w.fireInterval;   // v5.7：无限弹药 / 无需装填，只受射击间隔限制
            float cycle = (w.magSize - 1) * w.fireInterval + w.reloadTime;   // 打空后补满整匣 = 整匣装填时间
            return w.magSize * perHit / cycle;
        }

        // ==================================================================
        // 70. 烟花炮定位：对单持续 DPS 低于所有对单武器；对群（2 个目标）高于最强对单武器
        // ==================================================================
        [Test]
        public void Firework_Balance_SingleTargetLower_MultiTargetHigher_ThanSingleTargetWeapons()
        {
            WeaponDef bow = WeaponDatabase.ById("bow");
            WeaponDef musket = WeaponDatabase.ById("musket");
            WeaponDef cannon = WeaponDatabase.ById("cannon");
            WeaponDef bomb = WeaponDatabase.ById("bomb");
            WeaponDef fw = WeaponDatabase.ById("firework");

            float fwHit = fw.damage * Projectile.FireworkDamageMul;
            Assert.AreEqual(22f, fwHit, 0.001f, "烟花炮单发对单伤害 = 基础 44 × 50% = 22");

            float fwSingle = SustainedDps(fw, fwHit);
            // v5.3 穿透削减：第 1 个目标 100%，第 2 个 90%，第 3 个 81%…（最低 50%）
            float fwGroup2 = fwSingle * (1f + Projectile.FireworkPenetrationMul(1));
            float fwGroup3 = fwSingle * (1f + Projectile.FireworkPenetrationMul(1) + Projectile.FireworkPenetrationMul(2));
            float bowDps = SustainedDps(bow, bow.damage);
            float musketDps = SustainedDps(musket, musket.damage);
            float cannonDps = SustainedDps(cannon, cannon.damage);
            float bombDps = SustainedDps(bomb, bomb.damage);

            Assert.Less(fwSingle, bombDps, "烟花炮对单 DPS 应低于对单武器（炸药）");
            Assert.Less(fwSingle, cannonDps, "烟花炮对单 DPS 应低于火炮单体");
            Assert.Less(fwSingle, musketDps, "烟花炮对单 DPS 应低于火枪");
            // v5.7：弓箭取消装填、射击间隔 0.5s → 基础单箭持续 DPS = 6 / 0.5 = 12，低于烟花炮单发 19.6
            Assert.AreEqual(12f, bowDps, 0.01f, "v5.7：弓箭基础持续 DPS = 6 / 0.50 = 12（无限弹药无装填）");
            Assert.Greater(fwSingle, bowDps, "v5.7 弓箭改为 0.5s 间隔后，烟花炮对单 DPS（19.6）高于弓箭基础单箭（12）");
            Assert.Less(fwGroup2, musketDps, "v5.3 穿透削减后：2 个目标总 DPS 37.2 略低于火枪 37.3（不再「2 个就超」）");
            Assert.Greater(fwGroup2, bowDps, "2 个目标总 DPS 37.2 高于弓箭基础单箭（12）");
            Assert.Greater(fwGroup3, musketDps, "v5.3：命中 3 个目标（22 + 19.8 + 17.82）总 DPS 53.0 高于最强对单武器（火枪 37.3）");
        }

        // ==================================================================
        // 71. 敌人掉出关卡下沿判定死亡：推进关战区不会因为怪物掉下去而卡死
        // ==================================================================
        [UnityTest]
        public IEnumerator Enemy_FallingOutOfLevel_Dies_AndZoneStillAdvances()
        {
            yield return Boot();
            _gm.StartLevel(0);
            yield return null;
            PlayerController p = PlayerController.Instance;
            ZoneSpec zone = LevelDatabase.Levels[0].zones[0];

            MovePlayerAway(zone.triggerX + 0.2f);
            yield return null;
            Assert.IsTrue(_gm.Level.EncounterActive, "应进入第一个战区");
            // v5.0：整波错开出场，等第一只出现在场上
            float firstSpawnWait = Time.time + 1.5f;
            while (Enemy.All.Count == 0 && Time.time < firstSpawnWait)
            {
                p.Health.Heal(100f);
                yield return null;
            }
            Assert.Greater(Enemy.All.Count, 0, "进场应刷出第一波（至少第一只出场）");

            // 清掉除第一只以外的全部敌人，把剩下的那只丢到屏幕下方（模拟掉进地面缺口）
            Enemy survivor = Enemy.All[0];
            for (int i = Enemy.All.Count - 1; i >= 0; i--)
            {
                Enemy e = Enemy.All[i];
                if (e != null && e != survivor) e.TakeDamage(99999f, DamageSource.Other, 0f);
            }
            yield return null;
            Assert.IsTrue(survivor != null && survivor.IsAlive, "留一只存活敌人");

            Rigidbody2D rb = survivor.GetComponent<Rigidbody2D>();
            rb.bodyType = RigidbodyType2D.Kinematic;
            survivor.transform.position = new Vector3(survivor.transform.position.x, -8f, 0f);
            yield return null;
            yield return null;
            Assert.IsTrue(survivor == null, "掉出关卡下沿的敌人应判定死亡并销毁，不能永远留在屏幕外");
            Assert.AreEqual(0, _gm.Level.EncounterAliveCount, "战区不再把掉下去的敌人计为存活");

            // 名册没刷完时，后续整波仍会按节奏刷出，关卡不会卡死
            int before = _gm.Level.SpawnedTotal;
            float deadline = Time.time + 20f;
            while (Time.time < deadline && _gm.Level.SpawnedTotal <= before)
            {
                p.Health.Heal(100f);
                yield return null;
            }
            Assert.Greater(_gm.Level.SpawnedTotal, before, "掉落敌人结算后，后续整波仍会正常刷出");

            // 清空剩余名册后战区放行
            deadline = Time.time + 30f;
            while (Time.time < deadline && _gm.Level.EncounterActive)
            {
                p.Health.Heal(100f);
                if (Enemy.All.Count > 0)
                {
                    Enemy.DestroyAll();
                    yield return null;
                }
                yield return new WaitForSeconds(0.1f);
            }
            Assert.IsFalse(_gm.Level.EncounterActive, "清空战区全部敌人后应放行，关卡不会卡死");
        }

        // ==================================================================
        // 72. 单向平台：上升 / 脚底低于平台顶面时忽略碰撞，贴边起跳不再卡在半空；脚底到达顶面后正常落上去
        // ==================================================================
        [UnityTest]
        public IEnumerator Player_OneWayPlatform_NoSnagWhileRising_AndLandsFromAbove()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;

            // 1-1 的薄平台：中心 12、顶面 2.4、宽 5（x 9.5 ~ 14.5）
            Collider2D oneWay = null;
            foreach (GroundMarker g in GroundMarker.All)
            {
                Collider2D c = g != null ? g.SurfaceCollider : null;
                if (c == null || c.GetComponent<PlatformEffector2D>() == null) continue;
                if (Mathf.Abs(c.bounds.max.y - 2.4f) < 0.05f && Mathf.Abs(c.bounds.center.x - 12f) < 0.5f) { oneWay = c; break; }
            }
            Assert.IsNotNull(oneWay, "应找到 1-1 的薄平台（顶面 2.4）");

            System.Reflection.MethodInfo sync = typeof(PlayerController).GetMethod("UpdateOneWayCollisions",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(sync, "应存在 UpdateOneWayCollisions");

            // 站在平台正下方的地面（脚底 0）
            MovePlayerAway(12f);
            yield return null;
            sync.Invoke(p, new object[] { new Vector2(0f, 13.8f) });
            Assert.IsTrue(Physics2D.GetIgnoreCollision(p.BoxCollider, oneWay), "上升中应忽略单向平台（可从下方跳穿）");
            sync.Invoke(p, new object[] { new Vector2(0f, -2f) });
            Assert.IsTrue(Physics2D.GetIgnoreCollision(p.BoxCollider, oneWay), "脚底仍低于平台顶面时应继续忽略（不会挂在平台边上）");

            // 站到平台顶面：脚底到达顶面高度 → 恢复碰撞
            p.transform.position = new Vector3(12f, 2.4f + PlayerController.Height * 0.5f, 0f);
            sync.Invoke(p, new object[] { new Vector2(0f, 0f) });
            Assert.IsFalse(Physics2D.GetIgnoreCollision(p.BoxCollider, oneWay), "脚底到达平台顶面后应恢复碰撞，能正常站立");

            // 物理模拟「按住 D + 空格」从平台左侧贴边起跳：向右 7.5 + 向上 13.8，不应被平台边缘挂住。
            // 关闭自动物理、手动按固定步长推进，保证轨迹可复现。
            p.enabled = false;   // 关闭输入控制，手动驱动刚体
            Rigidbody2D rb = p.GetComponent<Rigidbody2D>();
            rb.gravityScale = p.gravityScale;
            rb.interpolation = RigidbodyInterpolation2D.None;
            Physics2D.simulationMode = SimulationMode2D.Script;
            try
            {
                rb.position = new Vector2(9.2f, PlayerController.Height * 0.5f + 0.03f);
                p.transform.position = new Vector3(rb.position.x, rb.position.y, 0f);
                rb.SetVelocity(new Vector2(7.5f, 13.8f));

                bool touchedTop = false;
                float hangTime = 0f, maxHang = 0f;
                for (int step = 0; step < 85; step++)   // 1.7 秒（留出从平台边缘滑落并落回地面的时间）
                {
                    Vector2 v = rb.GetVelocity();
                    sync.Invoke(p, new object[] { v });
                    Physics2D.Simulate(0.02f);
                    v = rb.GetVelocity();
                    float feet = rb.position.y - PlayerController.Height * 0.5f;
                    if (Mathf.Abs(feet - 2.4f) < 0.1f && Mathf.Abs(v.y) < 0.8f) touchedTop = true;
                    // 卡在半空的典型特征：脚底悬在地面与平台之间、且竖直速度接近 0
                    if (feet > 0.3f && feet < 2.1f && Mathf.Abs(v.y) < 0.3f) { hangTime += 0.02f; maxHang = Mathf.Max(maxHang, hangTime); }
                    else hangTime = 0f;
                }

                float finalFeet = rb.position.y - PlayerController.Height * 0.5f;
                Assert.IsTrue(touchedTop, "贴边起跳后应顺利穿过平台并从上方落到平台顶面");
                Assert.Less(maxHang, 0.2f, "不应悬在半空（卡住时间 " + maxHang.ToString("0.00") + " 秒）");
                Assert.Less(finalFeet, 0.2f, "越过平台后应落回地面，而不是卡在半空（最终脚底 " + finalFeet.ToString("0.00") + "）");
            }
            finally
            {
                Physics2D.simulationMode = SimulationMode2D.FixedUpdate;
            }
        }

        // ==================================================================
        // 73. 远程怪入场寻路 + 追击：射手走进战区时遇到地面断口会跨跳过去，不会直接掉进空隙；
        //     入场后玩家在射程外 → 继续主动追击（v5.3）到停步距离
        // ==================================================================
        [UnityTest]
        public IEnumerator Shooter_WalkIn_CrossesGaps_InsteadOfFalling()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            MovePlayerAway(2f);   // 玩家留在出生点，射手在远处走进来

            // 1-1 地面分段：0–22 与 25.5–46，中间 3.5 格断口
            Enemy left = Enemy.Spawn(EnemyKind.Shooter, new Vector2(28f, 0f), false, null, 18f);   // 从右往左跨断口
            Enemy right = Enemy.Spawn(EnemyKind.Shooter, new Vector2(15f, 0f), false, null, 28f);  // 从左往右跨断口
            yield return null;
            Assert.IsNotNull(left);
            Assert.IsNotNull(right);
            float minY = Mathf.Min(left.transform.position.y, right.transform.position.y);

            // v5.3：两名射手入场就位后，因玩家在射程外（且距离 > 停步距离 6.5）会继续追到玩家右侧约 6.5 格处
            float stopX = 2f + Enemy.ShooterChaseStopDist;
            float t0 = Time.time;
            while (Time.time - t0 < 18f)
            {
                p.Health.Heal(100f);
                if (left != null) minY = Mathf.Min(minY, left.transform.position.y);
                if (right != null) minY = Mathf.Min(minY, right.transform.position.y);
                bool leftDone = left == null || Mathf.Abs(left.transform.position.x - stopX) < 0.45f;
                bool rightDone = right == null || Mathf.Abs(right.transform.position.x - stopX) < 0.45f;
                if (leftDone && rightDone) break;
                yield return null;
            }

            Assert.IsTrue(left != null && left.IsAlive, "向左入场的射手不应掉出平台");
            Assert.IsTrue(right != null && right.IsAlive, "向右入场的射手不应掉出平台");
            Assert.Greater(minY, -0.3f, "入场 / 追击过程中不应掉进断口（最低 y=" + minY.ToString("0.00") + "）");
            Assert.Less(Mathf.Abs(left.transform.position.x - stopX), 0.9f, "向左入场的射手跨过断口并追击到停步距离（实际 x=" + left.transform.position.x.ToString("0.00") + "）");
            Assert.Less(Mathf.Abs(right.transform.position.x - stopX), 0.9f, "向右入场的射手跨过断口就位后折返追击到停步距离（实际 x=" + right.transform.position.x.ToString("0.00") + "）");
            Assert.Less(Mathf.Abs(left.transform.position.y - 0.58f), 0.25f, "射手应站在地面高度，而不是悬空 / 掉落");
            Assert.Less(Mathf.Abs(right.transform.position.y - 0.58f), 0.25f, "射手应站在地面高度，而不是悬空 / 掉落");
        }

        // ==================================================================
        // 74. 远程怪寻路：入场目标点落在平台空隙里时停在边缘，不会在空隙左右两侧来回跳；
        //     随后（v5.3）玩家在射程外 → 主动追击玩家，只跨过一次断口到达停步距离
        // ==================================================================
        [UnityTest]
        public IEnumerator Shooter_WalkIn_TargetInsideGap_DoesNotPingPong()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            MovePlayerAway(2f);

            // 1-1 地面断口：0–22 与 25.5–46；把入场目标放在空隙正中（23.7）
            Enemy shooter = Enemy.Spawn(EnemyKind.Shooter, new Vector2(28f, 0f), false, null, 23.7f);
            yield return null;
            Assert.IsNotNull(shooter);

            int crossings = 0;
            bool lastRight = true;
            float minY = 99f;
            float stopX = 2f + Enemy.ShooterChaseStopDist;
            float t0 = Time.time;
            while (Time.time - t0 < 14f)
            {
                p.Health.Heal(100f);
                if (shooter == null || !shooter.IsAlive) break;
                float x = shooter.transform.position.x;
                minY = Mathf.Min(minY, shooter.transform.position.y);
                bool right = x > 23.75f;
                if (right != lastRight) { crossings++; lastRight = right; }
                if (Mathf.Abs(x - stopX) < 0.45f) break;
                yield return null;
            }

            Assert.IsTrue(shooter != null && shooter.IsAlive, "射手不应掉出平台");
            Assert.Greater(minY, -0.3f, "射手不应掉进空隙");
            Assert.AreEqual(1, crossings, "入场目标在空隙里停在右缘 → 追击玩家时只跨过一次断口，不能来回跳（跨越次数 " + crossings + "）");
            Assert.Less(Mathf.Abs(shooter.transform.position.x - stopX), 0.9f, "追击到玩家附近停步距离后停下（实际 x=" + shooter.transform.position.x.ToString("0.00") + "）");
            Assert.Less(Mathf.Abs(shooter.transform.position.y - 0.58f), 0.25f, "应站在地面高度");
        }

        // ==================================================================
        // 75. 首领蓄力冲击波：命中玩家造成击退与减速（冲刺无敌 / 受击无敌期间不触发）
        // ==================================================================
        [UnityTest]
        public IEnumerator Boss_ChargedBeam_Hit_KnocksBack_AndSlowsPlayer()
        {
            yield return Boot();
            _gm.StartLevel(LevelDatabase.IndexOf(0, 6));
            yield return null;
            Enemy boss = Enemy.Boss;
            PlayerController p = PlayerController.Instance;
            Assert.IsNotNull(boss);

            // 玩家站在首领左侧 6 格的地面上（冲击波路径内）
            MovePlayerAway(boss.transform.position.x - 6f);
            yield return null;
            float x0 = p.transform.position.x;

            // 下一招强制为蓄力冲击波
            SetPrivateField(boss, "_bossActionStep", 2);
            SetPrivateField(boss, "_bossAtkCd", 0f);

            bool hit = false;
            float hitX = 0f, hpAfter = 100f;
            float t0 = Time.time;
            while (Time.time - t0 < 3f)
            {
                if (p.Health.currentHp < 99.9f)
                {
                    hit = true;
                    hitX = p.transform.position.x;
                    hpAfter = p.Health.currentHp;
                    Assert.IsTrue(p.IsKnockedBack, "冲击波命中瞬间应处于击退状态");
                    Assert.IsTrue(p.IsSlowed, "冲击波命中应施加减速");
                    Assert.AreEqual(Enemy.BossBeamSlowFactor, p.SlowFactor, 0.001f, "减速倍率 ×0.6（−40%）");
                    Assert.Greater(p.SlowRemaining, Enemy.BossBeamSlowDuration - 0.3f, "减速应持续 2.5 秒");
                    break;
                }
                yield return null;
            }
            Assert.IsTrue(hit, "站在冲击波路径内应被命中");
            Assert.AreEqual(100f - (Enemy.BossBeamDamage + 100f * Enemy.BossHitMaxHpBonus), hpAfter, 0.05f,
                "冲击波伤害 26.4 + 20% 最大生命 = 46.4");
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();
            Assert.Less(prb.GetVelocity().x, -2f, "命中瞬间应获得沿冲击波方向（向左）的击退速度");

            yield return new WaitForSeconds(0.45f);
            Assert.Less(p.transform.position.x, x0 - 1.0f, "击退应把玩家明显推离原位（实际位移 " + (x0 - p.transform.position.x).ToString("0.00") + "）");
            Assert.IsFalse(p.IsKnockedBack, "击退持续 0.22 秒后结束");
            Assert.IsTrue(p.IsSlowed, "此时仍处于减速状态");

            yield return new WaitForSeconds(Enemy.BossBeamSlowDuration);
            Assert.IsFalse(p.IsSlowed, "减速 2.5 秒后结束");
            Assert.AreEqual(1f, p.SlowFactor, 0.0001f, "减速结束后移速恢复");
        }

        // ==================================================================
        // 76. 出怪节奏：高峰 / 低谷交替；v5.0：整波排队后逐只错开出场（不再同一帧全部刷出），高峰波大且间隔短、低谷波小且间隔长
        // ==================================================================
        [UnityTest]
        public IEnumerator SpawnCadence_PeakAndValley_BurstsSpawnWholeAtOnce()
        {
            yield return Boot();
            _gm.StartLevel(LevelDatabase.IndexOf(0, 3));   // 1-4 防守型
            yield return null;
            PlayerController p = PlayerController.Instance;
            MovePlayerAway(_gm.Level.Def.playerStart.x + LevelManager.SpawnUnlockDistance + 0.3f);
            yield return null;
            FieldInfo timerField = typeof(LevelManager).GetField("_spawnTimer", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(timerField, "应能读取 _spawnTimer");

            // ---- 高峰：一波 4~6 只同一帧全部刷出，下一波间隔很短 ----
            Enemy.DestroyAll();
            yield return null;
            SetPrivateField(_gm.Level, "_spawnTimer", 0f);
            SetPrivateField(_gm.Level, "_spawnCycleTimer", 0.1f);
            yield return null;
            int peakBurst = _gm.Level.LastBurstSize;
            Assert.IsTrue(_gm.Level.IsSpawnPeak, "此时应处于高峰");
            Assert.GreaterOrEqual(peakBurst, LevelManager.PeakBurstMin, "高峰每波至少 4 只");
            Assert.LessOrEqual(peakBurst, LevelManager.PeakBurstMax, "高峰每波最多 6 只");
            // v5.0：整波先排队、再逐只错开出场（不再同一帧全部刷出）
            Assert.AreEqual(0, Enemy.All.Count, "刚排队时场上不应瞬间出现整波");
            Assert.AreEqual(peakBurst, _gm.Level.PendingSpawnQueueCount, "整波敌人进入错开队列");
            float peakInterval = (float)timerField.GetValue(_gm.Level);
            Assert.LessOrEqual(peakInterval, LevelManager.PeakBurstIntervalMax * 1.3f, "高峰间隔应较短");
            SetPrivateField(_gm.Level, "_spawnTimer", 99f);   // 冻结下一波，便于观察本波逐只出场
            int peakMinSeen = peakBurst;
            float peakWait = Time.time + 3f;
            while (_gm.Level.PendingSpawnQueueCount > 0 && Time.time < peakWait)
            {
                peakMinSeen = Mathf.Min(peakMinSeen, Enemy.All.Count);
                yield return null;
            }
            Assert.Less(peakMinSeen, peakBurst, "高峰整波应逐只错开出场（出现过少于整波数量的中间状态）");
            Assert.AreEqual(peakBurst, Enemy.All.Count, "错开延迟结束后高峰整波全部出场");
            for (int i = 0; i < Enemy.All.Count; i++)
                Assert.IsFalse(Enemy.All[i].IsFlyer, "第一章（1-4）不应出现飞行怪");

            // ---- 低谷：一波 1~2 只，同样排队错开出场，下一波间隔比较长 ----
            Enemy.DestroyAll();
            yield return null;
            SetPrivateField(_gm.Level, "_spawnTimer", 0f);
            SetPrivateField(_gm.Level, "_spawnCycleTimer", LevelManager.SpawnPeakDuration + 1f);
            yield return null;
            int valleyBurst = _gm.Level.LastBurstSize;
            Assert.IsFalse(_gm.Level.IsSpawnPeak, "此时应处于低谷");
            Assert.GreaterOrEqual(valleyBurst, LevelManager.ValleyBurstMin, "低谷每波至少 1 只");
            Assert.LessOrEqual(valleyBurst, LevelManager.ValleyBurstMax, "低谷每波最多 2 只");
            Assert.AreEqual(0, Enemy.All.Count, "低谷刚排队时场上不应瞬间出现整波");
            Assert.AreEqual(valleyBurst, _gm.Level.PendingSpawnQueueCount, "低谷整波敌人进入错开队列");
            float valleyInterval = (float)timerField.GetValue(_gm.Level);
            Assert.GreaterOrEqual(valleyInterval, LevelManager.ValleyBurstIntervalMin * 0.7f, "低谷间隔应较长");
            SetPrivateField(_gm.Level, "_spawnTimer", 99f);
            int valleyMinSeen = valleyBurst;
            float valleyWait = Time.time + 3f;
            while (_gm.Level.PendingSpawnQueueCount > 0 && Time.time < valleyWait)
            {
                valleyMinSeen = Mathf.Min(valleyMinSeen, Enemy.All.Count);
                yield return null;
            }
            Assert.Less(valleyMinSeen, valleyBurst, "低谷整波同样逐只出场（出现少于整波数量的中间状态）");
            Assert.AreEqual(valleyBurst, Enemy.All.Count, "错开延迟结束后低谷整波全部出场");

            Assert.Greater(peakBurst, valleyBurst, "高峰一波应比低谷一波出怪更多");
            Assert.Less(peakInterval, valleyInterval, "高峰波间隔应明显短于低谷波间隔（短 " + peakInterval.ToString("0.0") + "s / 长 " + valleyInterval.ToString("0.0") + "s）");
        }

        // ==================================================================
        // 77. 同种怪移速小幅波动、首次抬手时间有小幅差别；两种远程怪攻速加快
        // ==================================================================
        [UnityTest]
        public IEnumerator Enemies_SpeedVariance_FirstAttackVariance_AndFasterRanged()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            MovePlayerAway(2f);

            // 远程攻速加快（旧版射手间隔 1.9 秒）
            Assert.Less(Enemy.ShooterInterval, 1.9f, "地面射手攻击间隔由 1.9 秒缩短");
            Assert.AreEqual(1.5f, Enemy.ShooterInterval, 0.0001f, "v4.7：地面射手攻击间隔 1.35 → 1.5 秒");
            Assert.AreEqual(1.5f, Enemy.FlyerInterval, 0.0001f, "飞行怪攻击间隔 1.5 秒");
            Assert.LessOrEqual(Enemy.ShooterInterval, Enemy.FlyerInterval, "地面射手射速不慢于飞行怪");

            // 同种怪移速有波动
            HashSet<float> speeds = new HashSet<float>();
            for (int i = 0; i < 12; i++)
            {
                Enemy r = Enemy.Spawn(EnemyKind.Rusher, new Vector2(6f + i * 1.1f, 0f));
                Assert.GreaterOrEqual(r.SpeedVariance, Enemy.SpeedVarianceMin - 0.0001f, "移速波动下限 ×0.90");
                Assert.LessOrEqual(r.SpeedVariance, Enemy.SpeedVarianceMax + 0.0001f, "移速波动上限 ×1.10");
                Assert.AreEqual(Enemy.RusherSpeed * r.SpeedVariance, r.MoveSpeed, 0.0005f, "实际移速 = 基础移速 × 波动倍率");
                speeds.Add(Mathf.Round(r.MoveSpeed * 1000f));
            }
            Assert.Greater(speeds.Count, 1, "同种怪移速应有随机波动，不能全部相同");

            // 同种远程怪首次抬手时间有小幅差别
            HashSet<float> firstShots = new HashSet<float>();
            for (int i = 0; i < 12; i++)
            {
                Enemy s = Enemy.Spawn(EnemyKind.Shooter, new Vector2(6f + i * 1.1f, 0f));
                Assert.AreEqual(Enemy.ShooterInterval, s.ShootInterval, 0.0001f, "射手使用加快后的射击间隔");
                Assert.GreaterOrEqual(s.ShootTimerRemaining, Enemy.ShooterInterval * Enemy.FirstAttackMinMul - 0.001f);
                Assert.LessOrEqual(s.ShootTimerRemaining, Enemy.ShooterInterval * Enemy.FirstAttackMaxMul + 0.001f);
                firstShots.Add(Mathf.Round(s.ShootTimerRemaining * 1000f));
            }
            Assert.Greater(firstShots.Count, 1, "同种远程怪首次抬手时间应有小幅差别");

            // 同种近战怪首次抬手同样有小幅差别
            HashSet<float> firstMelee = new HashSet<float>();
            for (int i = 0; i < 10; i++)
            {
                Enemy s = Enemy.Spawn(EnemyKind.Shield, new Vector2(6f + i * 1.1f, 0f));
                firstMelee.Add(Mathf.Round(s.MeleeCooldown * 1000f));
            }
            Assert.Greater(firstMelee.Count, 1, "同种近战怪首次抬手时间应有小幅差别");
            Enemy.DestroyAll();
        }

        // ==================================================================
        // 78. 飞行怪：从屏幕上方 / 右侧高处出现；悬停空中、远程攻击玩家（伤害与地面射手相同）、开火时小幅上下飞
        // ==================================================================
        [UnityTest]
        public IEnumerator Flyer_Hovers_AttacksWithShooterDamage_BobsWhileAttacking_AndSpawnsHigh()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            MovePlayerAway(10f);
            yield return null;

            // ---- 出生点：一半从屏幕上方、一半从右侧高于平台处出现 ----
            MethodInfo spawnFlyer = typeof(LevelManager).GetMethod("SpawnFlyer", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(spawnFlyer, "应存在飞行怪出生点方法 SpawnFlyer");
            Camera cam = Camera.main;
            float camTop = cam.transform.position.y + cam.orthographicSize;
            int fromTop = 0, fromRightHigh = 0;
            for (int i = 0; i < 24; i++)
            {
                Enemy f = (Enemy)spawnFlyer.Invoke(_gm.Level, new object[] { 0f, 20f, 20f });
                Vector2 pos = f.transform.position;
                bool top = pos.y > camTop;
                bool rightHigh = pos.x > 20f && pos.y > 4.5f;
                Assert.IsTrue(top || rightHigh, "飞行怪应从屏幕上方或右侧高于平台处出现（pos=" + pos.x.ToString("0.0") + "," + pos.y.ToString("0.0") + "）");
                if (top) fromTop++; else fromRightHigh++;
            }
            Assert.Greater(fromTop, 0, "应有从屏幕上方出现的飞行怪");
            Assert.Greater(fromRightHigh, 0, "应有从右侧高于平台位置出现的飞行怪");
            Enemy.DestroyAll();
            yield return null;

            // ---- 行为：悬停空中、远程攻击（伤害 = 地面射手子弹伤害）、开火时小幅上下飞 ----
            Enemy flyer = Enemy.Spawn(EnemyKind.Flyer, new Vector2(18f, 8f));
            yield return null;
            Assert.IsNotNull(flyer);
            Assert.IsTrue(flyer.IsFlyer);
            Rigidbody2D frb = flyer.GetComponent<Rigidbody2D>();
            Assert.AreEqual(0f, frb.gravityScale, 0.001f, "飞行怪不受重力");

            bool hit = false, sawBob = false;
            float hitDamage = 0f;
            float bobMin = 99f, bobMax = -99f;
            float hpBefore = p.Health.currentHp;
            float t0 = Time.time;
            while (Time.time - t0 < 9f)
            {
                if (flyer == null || !flyer.IsAlive) break;
                float y = flyer.transform.position.y;
                float hoverY = p.transform.position.y + Enemy.FlyerHoverHeight;
                if (flyer.IsFlyerBobbing)
                {
                    sawBob = true;
                    if (Mathf.Abs(y - hoverY) < 1.4f)
                    {
                        bobMin = Mathf.Min(bobMin, y);
                        bobMax = Mathf.Max(bobMax, y);
                    }
                }
                if (!hit && p.Health.currentHp < hpBefore - 0.01f)
                {
                    hit = true;
                    hitDamage = hpBefore - p.Health.currentHp;
                }
                if (hit && sawBob && bobMax - bobMin > 0.25f) break;
                yield return null;
            }

            Assert.IsTrue(hit, "飞行怪应远程攻击玩家");
            Assert.AreEqual(Enemy.ShooterBulletDamage * LevelDatabase.Levels[0].enemyDmgMul, hitDamage, 0.05f, "飞行怪子弹伤害应与地面射手相同（12 × 1-1 伤害倍率 0.85 = 10.2）");
            Assert.IsTrue(sawBob, "开火时应进入小幅上下飞状态");
            Assert.Greater(bobMax - bobMin, 0.25f, "开火时上下飞应产生明显高度变化（实际幅度 " + (bobMax - bobMin).ToString("0.00") + "）");
            Assert.Greater(flyer.transform.position.y, 2.5f, "飞行怪应保持在空中悬停，不会掉到地面");
            float dx = Mathf.Abs(flyer.transform.position.x - p.transform.position.x);
            Assert.Less(dx, 10f, "飞行怪应靠近并悬停在玩家附近（水平距离 " + dx.ToString("0.0") + "）");
        }

        // ==================================================================
        // 79. 第三章首领：单条追踪激光发射后紧接一轮三条分散射线（中间一条按同样方式瞄准玩家）
        // ==================================================================
        [UnityTest]
        public IEnumerator Boss_Chapter3_TripleLaser_AfterSingleAimLaser()
        {
            yield return Boot();
            _gm.StartLevel(LevelDatabase.IndexOf(2, 6));   // 3-7 第三章首领
            yield return null;
            Enemy boss = Enemy.Boss;
            PlayerController p = PlayerController.Instance;
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();
            Assert.IsNotNull(boss);

            // 玩家站在首领左侧 10 格地面上不动（不躲，方便验证中间射线瞄准玩家）
            Vector2 home = new Vector2(boss.transform.position.x - 10f, 0.63f);
            System.Action<Vector2> place = pos =>
            {
                p.transform.position = new Vector3(pos.x, pos.y, 0f);
                prb.SetVelocity(Vector2.zero);
            };
            place(home);
            yield return null;

            // 强制下一招 = 追踪激光（第三章 = DefChapter 2）
            SetPrivateField(boss, "_bossActionStep", 1);
            SetPrivateField(boss, "_bossAtkCd", 0f);

            bool sawSingle = false, sawTriple = false, tripleAfterSingle = false;
            bool tripleTrackFollowed = false, tripleLockHeld = false, singleLockSeen = false, tripleLockSeen = false;
            int singleRays = 0, tripleRays = 0;
            Vector2 singleLockTarget = Vector2.zero, tripleLockTarget = Vector2.zero, tripleLockDir = Vector2.zero, tripleOrigin = Vector2.zero;
            Vector2 singleLockDir = Vector2.zero;
            bool healedAtTriple = false;
            float tripleLockRemain = -1f;
            float hpBeforeTripleFire = -1f;

            float t0 = Time.time;
            while (Time.time - t0 < 12f && boss != null && boss.IsAlive)
            {
                if (!boss.IsAimingLaser)
                {
                    if (sawTriple) break;
                    p.Health.Heal(100f);
                    place(home);
                    yield return null;
                    continue;
                }

                if (!boss.IsAimTripleLaser)
                {
                    // ---- 第一条：单条追踪激光 ----
                    sawSingle = true;
                    singleRays = boss.AimRayCount;
                    p.Health.Heal(100f);
                    place(home);
                    if (boss.IsAimLaserLocked && !singleLockSeen)
                    {
                        singleLockSeen = true;
                        singleLockTarget = boss.AimLaserReticlePos;
                        singleLockDir = boss.AimLaserDir;
                    }
                    yield return null;
                    continue;
                }

                // ---- 第二条：三条分散射线 ----
                if (!sawTriple)
                {
                    sawTriple = true;
                    tripleAfterSingle = sawSingle;
                }
                tripleRays = boss.AimRayCount;
                place(home);
                if (!healedAtTriple)
                {
                    healedAtTriple = true;
                    p.Health.Heal(100f);
                }

                if (!boss.IsAimLaserLocked)
                {
                    // 追踪阶段：中间射线的准星跟随玩家（与单条瞄准模式相同）
                    if (Vector2.Distance(boss.AimLaserReticlePos, (Vector2)p.transform.position) < 0.7f)
                        tripleTrackFollowed = true;
                    yield return null;
                    continue;
                }

                if (!tripleLockSeen)
                {
                    tripleLockSeen = true;
                    tripleLockTarget = boss.AimLaserReticlePos;
                    tripleLockDir = boss.AimLaserDir;
                    tripleOrigin = boss.AimLaserOrigin;
                    tripleLockRemain = boss.AimLaserTimeRemaining;
                    hpBeforeTripleFire = p.Health.currentHp;
                }
                place(home);
                yield return null;
                if (boss.IsAimingLaser && tripleLockRemain - boss.AimLaserTimeRemaining > 0.15f)
                {
                    tripleLockHeld = true;
                    Assert.Less(Vector2.Distance(boss.AimLaserReticlePos, tripleLockTarget), 0.01f,
                        "三重射线锁定后中间准星应停在锁定位置");
                }
            }
            Time.timeScale = 1f;

            Assert.IsTrue(sawSingle && sawTriple, "第三章首领应依次放出单条射线与三条射线");
            Assert.IsTrue(tripleAfterSingle, "三条射线应紧接在单条射线之后");
            Assert.AreEqual(1, singleRays, "第一条为单条追踪激光");
            Assert.AreEqual(Enemy.BossAimTripleRayCount, tripleRays, "第二轮为三条射线");
            Assert.IsTrue(tripleTrackFollowed, "三条射线的中间一条应按单条射线的追踪方式瞄准玩家");
            Assert.IsTrue(tripleLockHeld, "三条射线的中间准星锁定后应停在原地");
            Assert.IsTrue(boss.BossUsedAimLaser, "应标记使用过追踪激光");
            Assert.IsTrue(boss.BossUsedTripleLaser, "应标记放出过三条分散射线");
            Assert.IsFalse(boss.IsAimingLaser, "三条射线放完后应结束该招式");

            // 中间一条瞄准玩家：中间方向 = 首领胸口指向锁定准星
            Vector2 expectCenter = (tripleLockTarget - tripleOrigin).normalized;
            Assert.Less(Vector2.Angle(tripleLockDir, expectCenter), 0.5f, "中间射线应瞄准锁定的玩家位置");
            Assert.Less(Vector2.Angle(singleLockDir, (singleLockTarget - boss.AimLaserOrigin).normalized), 0.5f,
                "单条射线同样瞄准锁定的玩家位置");

            // 三条射线分散开，且射线之间留有躲避空间
            Vector2[] dirs = Enemy.AimTripleDirections(tripleLockDir);
            Assert.AreEqual(3, dirs.Length, "三条射线");
            Assert.Less(Vector2.Angle(dirs[1], tripleLockDir), 0.01f, "中间一条即瞄准方向");
            Assert.AreEqual(Enemy.BossAimTripleSpreadDeg, Vector2.Angle(dirs[1], dirs[0]), 0.5f, "左侧射线偏离中间 18°");
            Assert.AreEqual(Enemy.BossAimTripleSpreadDeg, Vector2.Angle(dirs[1], dirs[2]), 0.5f, "右侧射线偏离中间 18°");
            Assert.Greater(Vector2.Angle(dirs[0], dirs[2]), Enemy.BossAimTripleSpreadDeg * 2f - 1f, "三条射线应明显分散开");
            float lockDist = Vector2.Distance(tripleLockTarget, tripleOrigin);
            Vector2 gapDir = Enemy.RotateDirection(tripleLockDir, Enemy.BossAimTripleSpreadDeg * 0.5f);
            Vector2 gapPoint = tripleOrigin + gapDir * lockDist;
            for (int i = 0; i < dirs.Length; i++)
            {
                Assert.IsFalse(Enemy.IsPointOnAimLaser(gapPoint, tripleOrigin, dirs[i], Enemy.BossAimLaserLength, Enemy.BossAimLaserHalfWidth),
                    "中间与侧边射线之间应留有躲避空隙（第 " + i + " 条不应覆盖）");
            }

            // 站在中间锁定位置不躲：三条射线只结算一次伤害（30 + 20% 最大生命 = 50）
            Assert.Greater(hpBeforeTripleFire, 90f, "三条射线发射前应已回满血");
            Assert.AreEqual(100f - (Enemy.BossAimLaserDamage + 100f * Enemy.BossHitMaxHpBonus), p.Health.currentHp, 0.5f,
                "站在中间射线锁定位置不躲，应只受一次 50 点伤害");
        }

        // ==================================================================
        // 80. 第一章不加飞行怪（推进名册 / 防守池 / 首领召唤），且第一章首领没有三重射线
        // ==================================================================
        [UnityTest]
        public IEnumerator Flyers_OnlyFromChapter2_And_Chapter1BossHasNoTripleLaser()
        {
            yield return Boot();

            // ---- 出怪池：1-4（第一章）不出飞行怪；2-4（第二章）会出飞行怪 ----
            MethodInfo pickDefend = typeof(LevelManager).GetMethod("RandomDefendKind", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(pickDefend, "应存在 RandomDefendKind");

            _gm.StartLevel(LevelDatabase.IndexOf(0, 3));   // 1-4 第一章防守
            yield return null;
            for (int i = 0; i < 300; i++)
            {
                EnemyKind k = (EnemyKind)pickDefend.Invoke(_gm.Level, null);
                Assert.AreNotEqual(EnemyKind.Flyer, k, "第一章防守关不应刷出飞行怪");
            }

            _gm.StartLevel(LevelDatabase.IndexOf(1, 3));   // 2-4 第二章防守
            yield return null;
            bool defendFlyer = false;
            for (int i = 0; i < 300 && !defendFlyer; i++)
            {
                if ((EnemyKind)pickDefend.Invoke(_gm.Level, null) == EnemyKind.Flyer) defendFlyer = true;
            }
            Assert.IsTrue(defendFlyer, "第二章防守关应会刷出飞行怪");

            // ---- 首领召唤：1-7（第一章）不召唤飞行怪 ----
            _gm.StartLevel(LevelDatabase.IndexOf(0, 6));
            yield return null;
            Enemy boss1 = Enemy.Boss;
            PlayerController p = PlayerController.Instance;
            SetPrivateField(boss1, "_bossActionStep", 3);   // 下一招 = 召唤爪牙
            SetPrivateField(boss1, "_bossAtkCd", 0f);
            float t0 = Time.time;
            while (!boss1.BossUsedSummon && Time.time - t0 < 3f) { p.Health.Heal(100f); yield return null; }
            Assert.IsTrue(boss1.BossUsedSummon, "第一章首领应完成召唤");
            int flyers1 = 0, minions1 = 0;
            for (int i = 0; i < Enemy.All.Count; i++)
            {
                Enemy e = Enemy.All[i];
                if (e == null || e.Kind == EnemyKind.Boss) continue;
                minions1++;
                if (e.IsFlyer) flyers1++;
            }
            Assert.Greater(minions1, 0, "第一章首领应召出爪牙");
            Assert.AreEqual(0, flyers1, "第一章首领不应召唤飞行怪");

            // ---- 第一章首领：追踪激光只有单条，没有三重射线 ----
            for (int i = Enemy.All.Count - 1; i >= 0; i--)
            {
                Enemy e = Enemy.All[i];
                if (e != null && e != boss1) e.TakeDamage(99999f, DamageSource.Other, 0f);
            }
            yield return new WaitForSeconds(0.9f);   // 等召唤招式结束回到待机
            SetPrivateField(boss1, "_bossActionStep", 1);   // 下一招 = 追踪激光
            SetPrivateField(boss1, "_bossAtkCd", 0f);
            t0 = Time.time;
            while (!boss1.BossUsedAimLaser && Time.time - t0 < 4f) { p.Health.Heal(100f); yield return null; }
            Assert.IsTrue(boss1.BossUsedAimLaser, "第一章首领应放出追踪激光");
            yield return new WaitForSeconds(0.3f);
            Assert.IsFalse(boss1.IsAimingLaser, "第一章首领单条激光后应直接结束招式");
            Assert.IsFalse(boss1.BossUsedTripleLaser, "第一章首领不应有三重射线");

            // ---- 第二章首领召唤会混入飞行怪 ----
            _gm.StartLevel(LevelDatabase.IndexOf(1, 6));   // 2-7
            yield return null;
            Enemy boss2 = Enemy.Boss;
            SetPrivateField(boss2, "_bossActionStep", 3);
            SetPrivateField(boss2, "_bossAtkCd", 0f);
            t0 = Time.time;
            while (!boss2.BossUsedSummon && Time.time - t0 < 3f) { p.Health.Heal(100f); yield return null; }
            Assert.IsTrue(boss2.BossUsedSummon, "第二章首领应完成召唤");
            int flyers2 = 0;
            for (int i = 0; i < Enemy.All.Count; i++)
            {
                Enemy e = Enemy.All[i];
                if (e != null && e.IsFlyer) flyers2++;
            }
            Assert.GreaterOrEqual(flyers2, 2, "第二章首领召唤 6 只应混入至少 2 只飞行怪（v5.5 约 50%，原约 1/3）");
        }

        // ==================================================================
        // 81. 武器 / 法术独立升级：伤害倍率只作用于该件武器 / 法术，满级被动按件解锁
        // ==================================================================
        [UnityTest]
        public IEnumerator PerItemUpgrade_WeaponAndSpellDamage_AndMaxPassive()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            MetaProgress meta = _gm.Meta;
            for (int i = 0; i < MetaProgress.WeaponCount; i++) meta.weaponLevels[i] = 1;
            for (int i = 0; i < MetaProgress.SpellCount; i++) meta.spellLevels[i] = 1;

            MovePlayerAway(6f);
            Enemy target = Enemy.Spawn(EnemyKind.Shooter, new Vector2(12f, 0f));
            target.Health.Init(500f);
            yield return null;

            PlayerShooter shooter = SelectWeapon(1);   // 火枪
            MethodInfo fireGun = typeof(PlayerShooter).GetMethod("FireGun", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(fireGun, "应存在 FireGun 方法");
            FieldInfo aimDirField = typeof(PlayerShooter).GetField("_aimDir", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(aimDirField, "应能读取 _aimDir");
            WeaponDef musket = WeaponDatabase.Guns[1];
            // 批量模式下鼠标在屏幕角落，_aimDir 会指向左下：测试直接指定向右瞄准后调用 FireGun
            aimDirField.SetValue(shooter, Vector2.right);
            fireGun.Invoke(shooter, new object[] { musket, new Vector2(12f, 0.6f) });
            yield return new WaitForSeconds(0.6f);
            Assert.AreEqual(500f - musket.damage, target.Health.currentHp, 0.05f, "火枪 Lv1 单发伤害 = 14 × 1.00");

            // 只把火枪升到满级：伤害 ×1.54，弓箭不受影响
            meta.weaponLevels[1] = MetaProgress.MaxWeaponLv;
            target.Health.Init(500f);
            aimDirField.SetValue(shooter, Vector2.right);
            fireGun.Invoke(shooter, new object[] { musket, new Vector2(12f, 0.6f) });
            yield return new WaitForSeconds(0.6f);
            Assert.AreEqual(500f - musket.damage * 1.54f, target.Health.currentHp, 0.05f, "火枪满级单发伤害 ×1.54");
            Assert.AreEqual(1f, meta.WeaponDamageMultiplier(0), 0.0005f, "弓箭不受火枪升级影响");

            // 法术：只把火球升到满级 → 火球伤害 46 × 1.54，寒霜不受影响
            meta.spellLevels[(int)SpellId.Fireball] = MetaProgress.MaxWeaponLv;
            meta.spellLevels[(int)SpellId.Frost] = 1;
            Enemy.DestroyAll();
            yield return null;
            Enemy spellTarget = Enemy.Spawn(EnemyKind.Shooter, new Vector2(12f, 0f));
            spellTarget.Health.Init(500f);
            yield return null;
            SpellCaster caster = SelectSpell(SpellId.Fireball);
            Assert.IsTrue(caster.TryCast(new Vector2(12f, 0.6f)), "火球施放成功");
            yield return new WaitForSeconds(0.5f);
            Assert.AreEqual(500f - SpellDatabase.FireballDamage * 1.54f, spellTarget.Health.currentHp, 0.15f, "火球满级伤害 46 × 1.54");
            Assert.AreEqual(1f, meta.SpellDamageMultiplier((int)SpellId.Frost), 0.0005f, "寒霜不受火球升级影响");
        }

        // ==================================================================
        // 82. 二周目困难模式：通关全部 21 关解锁；敌人数量 ×1.4、血量 ×1.5、掉落 ×2
        // ==================================================================
        [UnityTest]
        public IEnumerator HardMode_Unlock_EnemyCountHp_Drops()
        {
            yield return Boot();
            MetaProgress meta = _gm.Meta;
            Assert.IsFalse(meta.HardModeUnlocked, "未通关全部关卡时困难模式未解锁");
            Assert.IsFalse(meta.ToggleHardMode(), "未解锁时不能开启困难模式");
            Assert.IsFalse(meta.hardMode);

            for (int i = 0; i < MetaProgress.LevelCount; i++) meta.MarkCleared(i);
            Assert.IsTrue(meta.HardModeUnlocked, "通关全部 21 关后解锁二周目困难模式");
            Assert.IsTrue(meta.ToggleHardMode(), "解锁后可开启困难模式");
            Assert.IsTrue(meta.HardModeActive);

            _gm.StartLevel(0);
            yield return null;
            Assert.IsTrue(_gm.Level.HardMode, "困难模式下进入关卡应为困难模式");
            ZoneSpec zone = LevelDatabase.Levels[0].zones[0];
            int expectTotal = Mathf.CeilToInt(zone.TotalCount * MetaProgress.HardEnemyCountMul);
            Assert.AreEqual(expectTotal, _gm.Level.ZoneTotal(zone), "困难模式战区敌人数量 ×1.4");
            Assert.Greater(expectTotal, zone.TotalCount);

            MovePlayerAway(zone.triggerX + 0.2f);
            yield return null;
            Assert.IsTrue(_gm.Level.EncounterActive, "困难模式同样进入遭遇战");
            // v5.0：整波排队后错开出场；等队列清空后核对整波数量
            int hardBurst = _gm.Level.LastBurstSize;
            Assert.GreaterOrEqual(hardBurst, LevelManager.PeakBurstMin + 1, "困难模式每波数量 +1");
            Assert.AreEqual(hardBurst, Enemy.All.Count + _gm.Level.PendingSpawnQueueCount, "困难模式整波 = 已出场 + 队列");
            float hardWait = Time.time + 3f;
            while (_gm.Level.PendingSpawnQueueCount > 0 && Time.time < hardWait) yield return null;
            Assert.AreEqual(hardBurst, Enemy.All.Count, "错开延迟后困难模式整波全部出场");

            // 敌人血量 ×1.5（1-1 血量 ×0.75，困难 ×1.5：冲锋兵 50 × 0.75 × 1.5 = 56.25）
            Enemy rusher = Enemy.Spawn(EnemyKind.Rusher, new Vector2(20f, 0f));
            yield return null;
            Assert.AreEqual(Enemy.RusherBaseHp * LevelDatabase.Levels[0].enemyHpMul * MetaProgress.HardEnemyHpMul, rusher.Health.maxHp, 0.05f, "困难模式敌人血量 ×0.75（1-1）× 1.5");

            // 击杀掉落强化石 ×2（1 → 2）
            float matBefore = meta.materials;
            rusher.TakeDamage(99999f, DamageSource.Other, 0f);
            yield return null;
            Pickup.CollectAll();
            Assert.GreaterOrEqual(meta.materials - matBefore, 2f, "困难模式击杀掉落强化石 ×2");

            // 通关奖励：符石 4 → 8 颗、武器 / 法术碎片 6 → 12（击杀随机掉落的碎片另算）
            int shardsBefore = _gm.RunWeaponShards, spellShardsBefore = _gm.RunSpellShards;
            _gm.WinLevel();
            yield return null;
            Assert.AreEqual(GameState.Result, _gm.State);
            Assert.AreEqual(12, _gm.RunWeaponShards - shardsBefore, "困难模式通关武器碎片 ×2（6 → 12）");
            Assert.AreEqual(12, _gm.RunSpellShards - spellShardsBefore, "困难模式通关法术碎片 ×2（6 → 12）");
            Assert.AreEqual(8, meta.stones.Count, "困难模式普通关符石掉落 4 → 8 颗");
        }

        // ==================================================================
        // 83. 天赋树：整棵树 60 点 / 一周目 24 点（约四成）；满级 300 血、3+3 栏位、6 符石槽、掉落翻倍
        // ==================================================================
        [UnityTest]
        public IEnumerator TalentTree_Costs_HalfPerRun_AndEffects()
        {
            int totalCost = 0;
            foreach (int c in MetaProgress.TalentLoadoutCosts) totalCost += c;
            foreach (int c in MetaProgress.TalentRuneSlotCosts) totalCost += c;
            foreach (int c in MetaProgress.TalentHpCosts) totalCost += c;
            foreach (int c in MetaProgress.TalentDropCosts) totalCost += c;
            Assert.AreEqual(MetaProgress.TalentTreeTotalCost, totalCost, "整棵天赋树共 60 点");
            int perRun = 18 * MetaProgress.TalentPointsNormalLevel + 3 * MetaProgress.TalentPointsBossLevel;
            Assert.AreEqual(24, perRun, "通关一周目 21 关共 24 点（普通关 +1 ×18 + 首领关 +2 ×3）");
            Assert.Less(perRun, totalCost, "一周目 24 点不足以点满整棵树（60 点约四成）");

            MetaProgress m = new MetaProgress();
            Assert.AreEqual(100, m.MaxHp, "基础最大生命 100");
            Assert.AreEqual(2, m.LoadoutCapacity, "基础栏位 2");
            Assert.AreEqual(3, m.UnlockedSlotCount, "基础符石槽位 3");
            Assert.AreEqual(1f, m.DropMultiplier, 0.0001f, "基础掉落倍率 ×1");
            Assert.IsFalse(m.CanUpgradeTalent(TalentId.MaxHp), "没有天赋点不能升级");

            // 符石槽位天赋：每级固定 4 点，满级 3 级 → 6 槽（不再靠首领关解锁）
            m.talentPoints = 3;
            Assert.IsFalse(m.CanUpgradeTalent(TalentId.RuneSlot), "3 点不够升符石槽位（需 4 点）");
            m.talentPoints = 4;
            Assert.AreEqual(4, m.TalentNextCost(TalentId.RuneSlot), "符石槽位每级 4 天赋点");
            Assert.IsTrue(m.TryUpgradeTalent(TalentId.RuneSlot));
            Assert.AreEqual(4, m.UnlockedSlotCount, "符石槽位 1 级 → 4 槽");
            m.talentPoints = 8;
            Assert.IsTrue(m.TryUpgradeTalent(TalentId.RuneSlot));
            Assert.IsTrue(m.TryUpgradeTalent(TalentId.RuneSlot));
            Assert.AreEqual(6, m.UnlockedSlotCount, "符石槽位满级 3 级 → 6 槽");
            Assert.AreEqual(0, m.TalentNextCost(TalentId.RuneSlot), "满级后不能再升");
            Assert.IsFalse(m.TryUpgradeTalent(TalentId.MaxHp), "0 天赋点不能升级其他天赋");

            // 用一周目 24 点：最大血量 3 级（5+6+7=18）+ 掉落数量 1 级（6）= 24 点
            m = new MetaProgress();
            m.talentPoints = perRun;
            Assert.IsTrue(m.TryUpgradeTalent(TalentId.MaxHp));
            Assert.IsTrue(m.TryUpgradeTalent(TalentId.MaxHp));
            Assert.IsTrue(m.TryUpgradeTalent(TalentId.MaxHp));
            Assert.AreEqual(250, m.MaxHp, "3 级最大血量 250");
            Assert.IsTrue(m.TryUpgradeTalent(TalentId.DropRate));
            Assert.AreEqual(1.5f, m.DropMultiplier, 0.0001f, "掉落 1 级 ×1.5");
            Assert.AreEqual(0, m.talentPoints, "24 点正好用完");
            Assert.IsFalse(m.CanUpgradeTalent(TalentId.RuneSlot), "剩余天赋点不足（符石槽位需 4 点）");

            // 满级效果（含符石槽位 6 槽）
            m.talentPoints = 100;
            while (m.TryUpgradeTalent(TalentId.MaxHp)) { }
            while (m.TryUpgradeTalent(TalentId.DropRate)) { }
            while (m.TryUpgradeTalent(TalentId.RuneSlot)) { }
            Assert.IsTrue(m.TryUpgradeTalent(TalentId.Loadout));
            Assert.AreEqual(300, m.MaxHp, "满级最大生命 300");
            Assert.AreEqual(2f, m.DropMultiplier, 0.0001f, "满级掉落翻倍 ×2");
            Assert.AreEqual(3, m.LoadoutCapacity, "满级 3 武器 + 3 法术栏位");
            Assert.AreEqual(6, m.UnlockedSlotCount, "满级 6 个符石槽位");

            // 局内生效：300 血、3 武器 + 3 法术、Q 切换武器 / 法术、数字键共用
            yield return Boot();
            _gm.Meta.talentHp = MetaProgress.TalentHpMax;
            _gm.Meta.talentLoadout = MetaProgress.TalentLoadoutMax;
            for (int i = 0; i < MetaProgress.WeaponCount; i++) _gm.Meta.weaponUnlocked[i] = true;
            for (int i = 0; i < MetaProgress.SpellCount; i++) _gm.Meta.spellUnlocked[i] = true;
            _gm.Meta.weaponLoadout = new List<int> { 0, 1, 4 };
            _gm.Meta.spellLoadout = new List<int> { 0, 1, 2 };
            _gm.Meta.Normalize();
            _gm.StartLevel(0);
            yield return null;
            PlayerController p = PlayerController.Instance;
            Assert.AreEqual(300f, p.Health.maxHp, 0.01f, "天赋满级后玩家最大生命 300");
            Assert.AreEqual(300f, p.Health.currentHp, 0.01f);
            PlayerShooter shooter = PlayerShooter.Instance;
            SpellCaster caster = SpellCaster.Instance;
            Assert.AreEqual(3, shooter.GunCount, "武器栏位 3 个");
            Assert.AreEqual(3, caster.SlotCount, "法术栏位 3 个");
            Assert.AreEqual(4, shooter.GetGunId(2), "第 3 个武器栏位为烟花炮");
            Assert.AreEqual(PlayerShooter.WeaponMode.Gun, shooter.Mode);
            shooter.ToggleMode();
            Assert.AreEqual(PlayerShooter.WeaponMode.Spell, shooter.Mode, "Q 切到法术模式");
            shooter.SelectSpellSlot(2);
            Assert.AreEqual(2, caster.CurrentSlot, "法术模式下数字键 3 选第 3 个法术");
            shooter.ToggleMode();
            Assert.AreEqual(PlayerShooter.WeaponMode.Gun, shooter.Mode, "Q 切回武器模式");
            shooter.SelectSlot(2);
            Assert.AreEqual(2, shooter.CurrentSlot, "武器模式下数字键 3 选第 3 个武器");
        }

        // ==================================================================
        // 84. 武器 / 法术碎片掉落与局外解锁：普通关 6+6、Boss 关 15+15，碎片可解锁新武器
        // ==================================================================
        [UnityTest]
        public IEnumerator Shards_DropAndCollect_UnlockWeaponInMeta()
        {
            yield return Boot();
            _gm.ResetSave();   // 回到全新存档（只解锁 弓箭 / 火枪 与 火球 / 寒霜）
            yield return null;
            MetaProgress meta = _gm.Meta;
            Assert.IsFalse(meta.IsWeaponUnlocked(4), "烟花炮初始未解锁");

            _gm.StartLevel(0);
            yield return null;
            _gm.WinLevel();
            yield return null;
            Assert.AreEqual(6, _gm.RunWeaponShards, "普通关通关奖励 6 武器碎片");
            Assert.AreEqual(6, _gm.RunSpellShards, "普通关通关奖励 6 法术碎片");
            Assert.AreEqual(6, meta.weaponShards);
            Assert.AreEqual(6, meta.spellShards);
            Assert.AreEqual(1, _gm.RunTalentPoints, "普通关通关 +1 天赋点");
            Assert.AreEqual(1, meta.talentPoints);

            _gm.EnterHub();
            yield return null;
            Pickup.SpawnWeaponShard(Vector2.zero, 2);
            Pickup.SpawnSpellShard(Vector2.zero, 2);
            Pickup.CollectAll();
            Assert.AreEqual(8, meta.weaponShards, "拾取武器碎片 +2");
            Assert.AreEqual(8, meta.spellShards, "拾取法术碎片 +2");

            meta.materials = MetaProgress.UnlockMaterialCost;
            Assert.IsTrue(_gm.UnlockWeapon(4), "8 武器碎片 + 20 强化石解锁烟花炮");
            Assert.IsTrue(meta.IsWeaponUnlocked(4));
            Assert.AreEqual(0, meta.weaponShards);
            Assert.AreEqual(0, meta.materials);
            Assert.IsFalse(_gm.UnlockWeapon(4), "已解锁的武器不能重复解锁");

            _gm.StartLevel(LevelDatabase.IndexOf(0, 6));
            yield return null;
            _gm.WinLevel();
            yield return null;
            Assert.AreEqual(15, _gm.RunWeaponShards, "Boss 关通关奖励 15 武器碎片");
            Assert.AreEqual(15, _gm.RunSpellShards, "Boss 关通关奖励 15 法术碎片");
            Assert.AreEqual(2, _gm.RunTalentPoints, "首领关通关 +2 天赋点");
        }

        // ==================================================================
        // 85. 浴火复活 × 掉出地图：6 件浴火从地图缺口掉下去，复活后回到最近的安全位置并清零刚体速度，
        //     不会在下一帧继续触发死亡线；复活次数用完后再次掉出才判定失败
        // ==================================================================
        [UnityTest]
        public IEnumerator Revive_FallOutOfMap_ReturnsToSafeGround_AndDoesNotDieAgain()
        {
            yield return Boot();
            MetaProgress meta = _gm.Meta;
            UnlockAllStoneSlots(meta);
            SetStones(meta, Fill("zaisheng", 6), FillInt(3, 6));   // 6 紫生存类 = 生存 6 件套「浴火」
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            Rigidbody2D rb = p.GetComponent<Rigidbody2D>();
            Assert.IsNotNull(rb);
            Assert.IsTrue(RuneRuntime.Instance.Loadout.Set6(RuneCategory.Survival), "6 紫生存类应触发生存 6 件套");
            Assert.IsTrue(RuneRuntime.Instance.ReviveAvailable, "浴火复活应可用");

            // 在出生点站稳，记录安全位置
            p.Health.Init(100f);
            yield return null;
            yield return null;
            Vector3 safe = p.transform.position;
            Assert.Greater(safe.y, LevelManager.FallDeathY + 1f, "安全位置应在死亡线以上");
            Assert.IsTrue(p.IsGrounded, "出生点应站稳在地面上");

            // 从第一章地面缺口（x∈(22, 25.5)）上方自由下落，掉出屏幕
            p.transform.position = new Vector3(23.75f, 3f, 0f);
            rb.SetVelocity(Vector2.zero);

            float t0 = Time.time;
            while (RuneRuntime.Instance.ReviveAvailable && Time.time - t0 < 4f)
            {
                yield return null;
            }
            Assert.IsFalse(RuneRuntime.Instance.ReviveAvailable, "掉出屏幕应消耗浴火复活");
            Assert.AreEqual(GameState.Playing, _gm.State, "浴火复活后应继续战斗，而不是进入结算");
            Assert.IsFalse(p.Health.IsDead, "复活后不应处于死亡状态");
            Assert.AreEqual(25f, p.Health.currentHp, 0.1f, "以 25% 最大生命复活");

            // 复活瞬间：回到最近站稳的安全位置，且位于死亡线以上
            Assert.AreEqual(safe.x, p.transform.position.x, 0.05f, "复活后应回到最近的安全位置（x）");
            Assert.AreEqual(safe.y, p.transform.position.y, 0.05f, "复活后应回到最近的安全位置（y）");
            Assert.Greater(p.transform.position.y, LevelManager.FallDeathY + 1f, "复活后必须位于死亡线以上");

            // 直接验证「清零刚体速度」：给一个下落速度再拉回安全位置
            rb.SetVelocity(new Vector2(6f, -12f));
            Assert.IsTrue(p.RecoverToSafePosition(), "应能拉回安全位置");
            Assert.AreEqual(0f, rb.GetVelocity().x, 0.0001f, "拉回后水平速度清零");
            Assert.AreEqual(0f, rb.GetVelocity().y, 0.0001f, "拉回后垂直速度清零");

            // 等待 1.2 秒：确认复活后不会继续触发死亡线（不死亡、不结算，稳稳站在安全位置）
            float t1 = Time.time;
            while (Time.time - t1 < 1.2f)
            {
                yield return null;
                Assert.AreEqual(GameState.Playing, _gm.State, "复活后不应再触发掉出屏幕死亡");
                Assert.IsFalse(p.Health.IsDead, "复活后不应再次死亡");
            }
            Assert.Greater(p.transform.position.y, LevelManager.FallDeathY + 1f, "1.2 秒后角色仍应在死亡线以上");
            Assert.IsTrue(p.IsGrounded, "复活后应稳稳站在安全位置的地面上");

            // 复活次数已用完：再次从缺口掉下去应正常判定失败
            p.transform.position = new Vector3(23.75f, 3f, 0f);
            rb.SetVelocity(Vector2.zero);
            float t2 = Time.time;
            while (_gm.State == GameState.Playing && Time.time - t2 < 4f)
            {
                yield return null;
            }
            Assert.AreEqual(GameState.Result, _gm.State, "复活次数用完后再次掉出屏幕应进入结算");
            Assert.IsFalse(_gm.LastResultWon, "第二次掉出屏幕应判定失败");
        }

        // ==================================================================
        // 86. 文件型存档：Save/ 下 save.json / save_backup.json / save_temp.json，写临时→校验→替换→轮换备份；
        //     正式存档损坏自动读备份并保留损坏文件；两份都坏回全新进度且不丢损坏现场
        // ==================================================================
        [Test]
        public void SaveSystem_FileLayout_BackupRotation_AndCorruptFallback()
        {
            Assert.AreEqual("save.json", Path.GetFileName(SaveSystem.SavePath));
            Assert.AreEqual("save_backup.json", Path.GetFileName(SaveSystem.BackupPath));
            Assert.AreEqual("save_temp.json", Path.GetFileName(SaveSystem.TempPath));
            // 正式运行时目录为 persistentDataPath/Save/
            SaveSystem.DirectoryOverride = null;
            Assert.AreEqual("Save", Path.GetFileName(SaveSystem.SaveDirectory), "存档目录名为 Save");
            StringAssert.EndsWith(Path.Combine("Save", "save.json"), SaveSystem.SavePath, "正式存档为 Save/save.json");
            SaveSystem.DirectoryOverride = _testSaveDir;

            SaveSystem.Delete();
            Assert.IsFalse(File.Exists(SaveSystem.SavePath), "清空后没有正式存档");

            // 首次保存：只有正式存档，没有备份
            MetaProgress a = new MetaProgress();
            a.materials = 111;
            a.cleared[0] = true;
            Assert.IsTrue(SaveSystem.Save(a), "首次保存成功");
            Assert.IsTrue(File.Exists(SaveSystem.SavePath), "写入正式存档 save.json");
            Assert.IsFalse(File.Exists(SaveSystem.TempPath), "临时文件写完后不残留");
            Assert.IsFalse(File.Exists(SaveSystem.BackupPath), "首次保存没有上一份备份");
            string mainText = File.ReadAllText(SaveSystem.SavePath);
            StringAssert.Contains("\"version\": " + SaveSystem.CurrentVersion, mainText, "存档带版本号");
            StringAssert.Contains("\"data\"", mainText, "存档包含进度数据");
            StringAssert.Contains("\"savedAtUtc\"", mainText, "存档带写入时间");

            // 第二次保存：上一份正式存档轮换为备份
            MetaProgress b = new MetaProgress();
            b.materials = 222;
            b.cleared[0] = true;
            b.cleared[1] = true;
            Assert.IsTrue(SaveSystem.Save(b));
            Assert.IsTrue(File.Exists(SaveSystem.BackupPath), "第二次保存把上一份轮换为备份");
            StringAssert.Contains("111", File.ReadAllText(SaveSystem.BackupPath), "备份 = 上一份存档");
            StringAssert.Contains("222", File.ReadAllText(SaveSystem.SavePath), "正式存档 = 最新一份");
            Assert.AreEqual(222, SaveSystem.Load().materials);
            Assert.AreEqual(SaveLoadSource.Main, SaveSystem.LastLoadSource);
            Assert.AreEqual("", SaveSystem.LastLoadNotice, "正常读档没有提示");

            // 正式存档损坏：自动读备份、把正式存档恢复成备份内容，损坏文件保留为 save_corrupt.json
            File.WriteAllText(SaveSystem.SavePath, "{ \"version\": 1, \"data\": { \"materials\": 99, TRUNCATED");
            MetaProgress recovered = SaveSystem.Load();
            Assert.AreEqual(SaveLoadSource.Backup, SaveSystem.LastLoadSource, "正式存档损坏时自动读取备份");
            Assert.AreEqual(111, recovered.materials, "恢复的是上一份备份进度");
            Assert.IsTrue(File.Exists(SaveSystem.CorruptPath), "损坏的正式存档保留为 save_corrupt.json");
            StringAssert.Contains("TRUNCATED", File.ReadAllText(SaveSystem.CorruptPath), "保留的是损坏现场");
            Assert.IsNotEmpty(SaveSystem.LastLoadNotice, "给玩家恢复提示");
            Assert.IsFalse(File.Exists(SaveSystem.TempPath), "恢复后无临时文件残留");
            MetaProgress again = SaveSystem.Load();
            Assert.AreEqual(SaveLoadSource.Main, SaveSystem.LastLoadSource, "恢复后正式存档可正常读取");
            Assert.AreEqual(111, again.materials);

            // 恢复后再保存：损坏文件不能顶掉备份，备份仍是上一份有效存档
            MetaProgress c = new MetaProgress();
            c.materials = 333;
            Assert.IsTrue(SaveSystem.Save(c));
            Assert.AreEqual(333, SaveSystem.Load().materials);
            StringAssert.Contains("111", File.ReadAllText(SaveSystem.BackupPath), "备份保持为上一份有效存档");

            // 正式存档与备份都损坏：返回全新进度，两份损坏文件都保留
            File.WriteAllText(SaveSystem.SavePath, "not json at all");
            File.WriteAllText(SaveSystem.BackupPath, "also broken");
            MetaProgress fresh = SaveSystem.Load();
            Assert.AreEqual(SaveLoadSource.New, SaveSystem.LastLoadSource, "两份都损坏时回到全新进度");
            Assert.AreEqual(0, fresh.materials);
            Assert.IsTrue(File.Exists(SaveSystem.CorruptPath) && File.Exists(SaveSystem.BackupCorruptPath), "两份损坏存档分别保留");
            Assert.IsNotEmpty(SaveSystem.LastLoadNotice);

            // 之后玩家有操作触发保存：损坏文件已隔离，新存档正常写入，不会把损坏内容当成备份
            Assert.IsTrue(SaveSystem.Save(fresh));
            Assert.IsTrue(File.Exists(SaveSystem.SavePath));
            Assert.IsFalse(File.Exists(SaveSystem.BackupPath), "没有合法旧存档时不产生备份");
            Assert.AreEqual(0, SaveSystem.Load().materials);
        }

        // ==================================================================
        // 87. 存档版本与非法字段检查：负资源 / 越界等级 / 未知符石 / 超槽位镶嵌等自动修复；
        //     版本高于当前支持的存档不直接读取（保留现场并回退）
        // ==================================================================
        [Test]
        public void SaveSystem_InvalidFieldsRepaired_AndNewerVersionRejected()
        {
            SaveSystem.Delete();

            // 直接写入带非法字段的存档（绕过 Save 的写入校验）
            MetaProgress dirty = new MetaProgress();
            dirty.materials = -50;
            dirty.weaponShards = MetaProgress.MaxResource + 100;
            dirty.talentPoints = -3;
            dirty.weaponLevels[0] = 99;
            dirty.spellLevels[0] = -4;
            dirty.talentHp = 99;
            dirty.talentDrop = -1;
            dirty.talentLoadout = 7;
            dirty.talentRuneSlot = 99;
            dirty.stones.Add(new RuneStone("not_a_rune", 4));          // 未知符石
            dirty.stones.Add(new RuneStone("lianji", 99));             // 稀有度越界
            dirty.stones.Add(new RuneStone("zaisheng", 4, true, 5f));  // 波动倍率越界
            dirty.bestRaceTime[0] = -12f;
            dirty.bestSurvivalTime = -1f;
            dirty.hardMode = true;   // 未通关 21 关却打开了困难模式

            Directory.CreateDirectory(SaveSystem.SaveDirectory);
            File.WriteAllText(SaveSystem.SavePath,
                JsonUtility.ToJson(new SaveEnvelope { version = SaveSystem.CurrentVersion, savedAtUtc = "test", data = dirty }, true));

            MetaProgress loaded = SaveSystem.Load();
            Assert.AreEqual(SaveLoadSource.Main, SaveSystem.LastLoadSource, "字段非法的存档仍可读取并修复");
            Assert.Greater(SaveSystem.LastRepairCount, 0, "非法字段检查应报告并修复问题");
            Assert.AreEqual(0, loaded.materials, "负资源 → 0");
            Assert.AreEqual(MetaProgress.MaxResource, loaded.weaponShards, "超上限资源夹回上限");
            Assert.AreEqual(0, loaded.talentPoints);
            Assert.AreEqual(MetaProgress.MaxWeaponLv, loaded.WeaponLevel(0), "越界等级夹回 Lv10");
            Assert.AreEqual(1, loaded.spellLevels[0], "等级下限 1");
            Assert.AreEqual(MetaProgress.TalentHpMax, loaded.talentHp);
            Assert.AreEqual(0, loaded.talentDrop);
            Assert.AreEqual(MetaProgress.TalentLoadoutMax, loaded.talentLoadout);
            Assert.AreEqual(MetaProgress.TalentRuneSlotMax, loaded.talentRuneSlot, "符石槽位天赋越界夹回满级 3");
            Assert.AreEqual(2, loaded.stones.Count, "未知符石被移除");
            Assert.AreEqual("lianji", loaded.stones[0].id);
            Assert.AreEqual(4, loaded.stones[0].rarity, "稀有度夹回 0..4");
            Assert.AreEqual(1.1f, loaded.stones[1].valueMul, 0.0001f, "波动倍率夹回 ±10%");
            Assert.AreEqual(0f, loaded.bestRaceTime[0]);
            Assert.AreEqual(0f, loaded.bestSurvivalTime);
            Assert.IsFalse(loaded.hardMode, "未解锁时困难模式强制关闭");

            // 修复后重新保存 → 再读档不再报告任何非法字段
            Assert.IsTrue(SaveSystem.Save(loaded));
            Assert.AreEqual(0, SaveSystem.LastRepairCount, "保存校验时数据已合法");
            SaveSystem.Load();
            Assert.AreEqual(0, SaveSystem.LastRepairCount, "合法存档读档不产生修复");

            // v1 → v2 迁移：旧版「通关每章首领关多开 1 个符石槽」折算为「符石槽位」天赋等级（1 章首领 → 1 级 → 4 槽）
            MetaProgress v1 = new MetaProgress();
            v1.materials = 321;
            v1.cleared[LevelDatabase.IndexOf(0, LevelDatabase.StagesPerChapter - 1)] = true;
            v1.talentRuneSlot = 0;   // 旧版没有这个字段
            v1.AddStone(new RuneStone("jiqu", (int)RuneRarity.Purple, true));
            File.WriteAllText(SaveSystem.SavePath,
                JsonUtility.ToJson(new SaveEnvelope { version = 1, savedAtUtc = "v1", data = v1 }, true));
            if (File.Exists(SaveSystem.BackupPath)) File.Delete(SaveSystem.BackupPath);
            MetaProgress fromV1 = SaveSystem.Load();
            Assert.AreEqual(SaveLoadSource.Main, SaveSystem.LastLoadSource, "v1 存档可正常读取并迁移");
            Assert.AreEqual(321, fromV1.materials, "v1 进度保留");
            Assert.AreEqual(1, fromV1.talentRuneSlot, "旧版通关 1 章首领关 → 符石槽位天赋折算 1 级");
            Assert.AreEqual(4, fromV1.UnlockedSlotCount, "迁移后仍保留 4 个符石槽（不丢失已开槽位）");
            Assert.AreEqual(1, fromV1.EquippedCount, "迁移后已镶嵌符石保留");

            // 版本高于当前支持的存档：不直接读取，保留为损坏文件，回到全新进度
            File.WriteAllText(SaveSystem.SavePath,
                JsonUtility.ToJson(new SaveEnvelope { version = SaveSystem.CurrentVersion + 5, savedAtUtc = "future", data = new MetaProgress() }, true));
            if (File.Exists(SaveSystem.BackupPath)) File.Delete(SaveSystem.BackupPath);
            MetaProgress afterFuture = SaveSystem.Load();
            Assert.AreEqual(SaveLoadSource.New, SaveSystem.LastLoadSource, "版本高于当前支持的存档不直接读取");
            Assert.AreEqual(0, afterFuture.materials);
            Assert.IsTrue(File.Exists(SaveSystem.CorruptPath), "高版本存档保留为 save_corrupt.json，不丢数据");
            StringAssert.Contains("\"version\"", File.ReadAllText(SaveSystem.CorruptPath));
            Assert.IsNotEmpty(SaveSystem.LastLoadNotice);
        }

        // ==================================================================
        // 88. 旧版存档迁移（PlayerPrefs / 无版本号旧文件）+ 玩家主动重置会清掉正式 / 备份 / 损坏 / 旧键
        // ==================================================================
        [UnityTest]
        public IEnumerator SaveSystem_LegacyMigration_AndResetClearsBackupAndLegacy()
        {
            yield return Boot();   // ResetSave 在测试目录建好全新存档
            SaveSystem.Delete();
            Assert.IsFalse(File.Exists(SaveSystem.SavePath));

            // 旧版 PlayerPrefs 存档（无版本号，直接是 MetaProgress JSON）→ 自动迁移为文件存档
            MetaProgress legacy = new MetaProgress();
            legacy.materials = 77;
            legacy.weaponShards = 9;
            legacy.cleared[0] = true;
            legacy.cleared[1] = true;
            legacy.AddStone(new RuneStone("lianji", 3));
            PlayerPrefs.SetString(SaveSystem.SaveKey, JsonUtility.ToJson(legacy));
            PlayerPrefs.Save();

            MetaProgress migrated = SaveSystem.Load();
            Assert.AreEqual(SaveLoadSource.Legacy, SaveSystem.LastLoadSource, "旧版 PlayerPrefs 存档自动迁移");
            Assert.AreEqual(77, migrated.materials, "迁移保留旧进度");
            Assert.AreEqual(9, migrated.weaponShards);
            Assert.IsTrue(migrated.cleared[0] && migrated.cleared[1]);
            Assert.AreEqual(1, migrated.stones.Count);
            Assert.IsTrue(File.Exists(SaveSystem.SavePath), "迁移后写入新的文件存档");
            StringAssert.Contains("\"version\": " + SaveSystem.CurrentVersion, File.ReadAllText(SaveSystem.SavePath), "迁移后带版本号");
            Assert.IsFalse(PlayerPrefs.HasKey(SaveSystem.SaveKey), "迁移成功后删除旧 PlayerPrefs 键");
            Assert.IsNotEmpty(SaveSystem.LastLoadNotice);
            MetaProgress reloaded = SaveSystem.Load();
            Assert.AreEqual(SaveLoadSource.Main, SaveSystem.LastLoadSource, "迁移后下次启动直接读文件存档");
            Assert.AreEqual(77, reloaded.materials);

            // 无版本号的旧格式文件放在 save.json 也能按旧版本迁移读取
            MetaProgress oldFile = new MetaProgress();
            oldFile.materials = 88;
            File.WriteAllText(SaveSystem.SavePath, JsonUtility.ToJson(oldFile));
            MetaProgress fromOldFile = SaveSystem.Load();
            Assert.AreEqual(SaveLoadSource.Main, SaveSystem.LastLoadSource);
            Assert.AreEqual(88, fromOldFile.materials, "无版本号的旧格式文件按旧版本迁移读取");

            // 玩家主动重置：正式 / 备份 / 损坏 / 旧版键全部清除，不会「复活」旧进度
            _gm.Meta.materials = 555;
            SaveSystem.Save(_gm.Meta);
            _gm.Meta.materials = 666;
            SaveSystem.Save(_gm.Meta);
            Assert.IsTrue(File.Exists(SaveSystem.BackupPath), "重置前存在备份");
            File.WriteAllText(SaveSystem.CorruptPath, "corrupt");
            PlayerPrefs.SetString(SaveSystem.SaveKey, JsonUtility.ToJson(legacy));
            _gm.ResetSave();
            Assert.IsFalse(File.Exists(SaveSystem.BackupPath), "重置后不保留旧备份");
            Assert.IsFalse(File.Exists(SaveSystem.CorruptPath), "重置后不保留损坏文件");
            Assert.IsFalse(PlayerPrefs.HasKey(SaveSystem.SaveKey), "重置后清掉旧版 PlayerPrefs 键");
            Assert.AreEqual(0, _gm.Meta.materials, "重置后为全新进度");
            MetaProgress afterReset = SaveSystem.Load();
            Assert.AreEqual(SaveLoadSource.Main, SaveSystem.LastLoadSource, "重置后读到的是新的正式存档");
            Assert.AreEqual(0, afterReset.materials, "重置后读档不会恢复旧进度");
            Assert.IsFalse(afterReset.cleared[0], "通关记录一并清空");
        }

        // ==================================================================
        // 89. 天赋点重复获取规则：普通模式首领关 / 困难模式所有关卡可重复获得；普通模式普通关仅首次通关给点
        // ==================================================================
        [UnityTest]
        public IEnumerator TalentPoints_OnlyBossOrHardMode_GrantOnRepeatClear()
        {
            yield return Boot();   // 全新存档
            MetaProgress meta = _gm.Meta;

            // ---- 普通模式普通关（1-1 推进）：首次 +1，重复通关 +0 ----
            _gm.StartLevel(0);
            yield return null;
            _gm.WinLevel();
            yield return null;
            Assert.AreEqual(1, _gm.RunTalentPoints, "普通关首次通关 +1 天赋点");
            Assert.AreEqual(1, meta.talentPoints);
            _gm.EnterHub();
            yield return null;

            _gm.StartLevel(0);
            yield return null;
            _gm.WinLevel();
            yield return null;
            Assert.AreEqual(0, _gm.RunTalentPoints, "普通关重复通关不再给天赋点");
            Assert.AreEqual(1, meta.talentPoints, "天赋点总数不增加");
            _gm.EnterHub();
            yield return null;

            // 普通模式防守关（1-4，同样不是首领关）：首次 +1，重复 +0
            _gm.StartLevel(LevelDatabase.IndexOf(0, 3));
            yield return null;
            _gm.WinLevel();
            yield return null;
            Assert.AreEqual(1, _gm.RunTalentPoints, "普通模式防守关首次通关 +1");
            _gm.EnterHub();
            yield return null;
            _gm.StartLevel(LevelDatabase.IndexOf(0, 3));
            yield return null;
            _gm.WinLevel();
            yield return null;
            Assert.AreEqual(0, _gm.RunTalentPoints, "普通模式防守关重复通关不再给点");
            _gm.EnterHub();
            yield return null;

            // ---- 普通模式首领关（1-7）：每次通关 +2，可重复 ----
            _gm.StartLevel(LevelDatabase.IndexOf(0, 6));
            yield return null;
            _gm.WinLevel();
            yield return null;
            Assert.AreEqual(2, _gm.RunTalentPoints, "首领关首次通关 +2 天赋点");
            int before = meta.talentPoints;
            _gm.EnterHub();
            yield return null;
            _gm.StartLevel(LevelDatabase.IndexOf(0, 6));
            yield return null;
            _gm.WinLevel();
            yield return null;
            Assert.AreEqual(2, _gm.RunTalentPoints, "普通模式首领关重复通关仍 +2");
            Assert.AreEqual(before + 2, meta.talentPoints, "首领关可重复获取天赋点");
            _gm.EnterHub();
            yield return null;

            // ---- 困难模式：所有关卡（含普通关）重复通关都给点 ----
            for (int i = 0; i < MetaProgress.LevelCount; i++) meta.MarkCleared(i);
            Assert.IsTrue(meta.ToggleHardMode(), "通关 21 关后可开启困难模式");
            Assert.IsTrue(meta.HardModeActive);

            _gm.StartLevel(0);   // 1-1 困难（已通关过的普通关）
            yield return null;
            Assert.IsTrue(_gm.IsHardRun && _gm.Level.HardMode, "应为困难模式闯关");
            _gm.WinLevel();
            yield return null;
            Assert.AreEqual(1, _gm.RunTalentPoints, "困难模式普通关通关 +1");
            _gm.EnterHub();
            yield return null;
            before = meta.talentPoints;
            _gm.StartLevel(0);
            yield return null;
            _gm.WinLevel();
            yield return null;
            Assert.AreEqual(1, _gm.RunTalentPoints, "困难模式普通关重复通关仍给天赋点");
            Assert.AreEqual(before + 1, meta.talentPoints);
            _gm.EnterHub();
            yield return null;

            _gm.StartLevel(LevelDatabase.IndexOf(0, 6));   // 1-7 困难首领
            yield return null;
            _gm.WinLevel();
            yield return null;
            Assert.AreEqual(2, _gm.RunTalentPoints, "困难模式首领关通关 +2");
            _gm.EnterHub();
            yield return null;
            before = meta.talentPoints;
            _gm.StartLevel(LevelDatabase.IndexOf(0, 6));
            yield return null;
            _gm.WinLevel();
            yield return null;
            Assert.AreEqual(2, _gm.RunTalentPoints, "困难模式首领关重复通关仍 +2");
            Assert.AreEqual(before + 2, meta.talentPoints);
        }

        // ==================================================================
        // 90. 飞行自爆兵：血量极低 / 移速快 / 接触玩家后停在原地引信延迟 → 自爆伤害附近玩家与怪物；
        //     引信期间玩家离开爆炸范围即可躲避
        // ==================================================================
        [UnityTest]
        public IEnumerator Bomber_HomesToPlayer_FusesAndExplodes_HurtsPlayerAndMonsters_PlayerCanDodge()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            MovePlayerAway(8f);       // 站在 x=8 的地面上
            yield return null;
            yield return null;

            // ---- 基础属性：血量极低、移速快、无重力 ----
            Assert.AreEqual(14f, Enemy.BomberBaseHp, 0.001f, "自爆兵基础血量极低");
            Assert.Less(Enemy.BomberBaseHp, Enemy.FlyerBaseHp, "自爆兵血量低于飞行怪");
            Assert.Greater(Enemy.BomberSpeed, Enemy.RusherSpeed, "自爆兵移速快于冲锋兵");
            Assert.Greater(Enemy.BomberFuseTime, 0.3f, "贴附后应有可躲避的引信延迟");

            // ---- 场景 1：玩家站着不动 → 被炸到；附近怪物同样被炸到 ----
            p.Health.Init(100f);
            Enemy bomber = Enemy.Spawn(EnemyKind.Bomber, new Vector2(10.2f, 3f));
            yield return null;
            Assert.IsNotNull(bomber);
            Assert.IsTrue(bomber.IsBomber, "应为飞行自爆兵");
            Assert.AreEqual(Enemy.BomberBaseHp * LevelDatabase.Levels[0].enemyHpMul, bomber.Health.maxHp, 0.01f, "1-1 血量 = 基础 14 × 0.75 = 10.5");
            Assert.GreaterOrEqual(bomber.MoveSpeed, Enemy.BomberSpeed * Enemy.SpeedVarianceMin - 0.001f, "移速快（含 ±10% 波动）");
            Assert.LessOrEqual(bomber.MoveSpeed, Enemy.BomberSpeed * Enemy.SpeedVarianceMax + 0.001f);
            Rigidbody2D brb = bomber.GetComponent<Rigidbody2D>();
            Assert.AreEqual(0f, brb.gravityScale, 0.001f, "自爆兵飞行不受重力");
            Assert.IsFalse(bomber.IsBomberAttached, "初始尚未贴附");

            // 等它追到玩家身上：停住 + 开始引信
            float t0 = Time.time;
            while (!bomber.IsBomberAttached && Time.time - t0 < 3f) yield return null;
            Assert.IsTrue(bomber.IsBomberAttached, "自爆兵接触玩家后应进入引信状态");
            Vector3 attachPos = bomber.transform.position;
            Assert.Less(Vector2.Distance(attachPos, p.transform.position), 1.2f, "自爆兵应停在玩家位置附近");
            yield return null;
            Assert.LessOrEqual(brb.GetVelocity().magnitude, 0.05f, "贴附后停在原地（刚体速度清零）");
            Assert.Less(Vector2.Distance(bomber.transform.position, attachPos), 0.05f, "引信期间停留在原地不移动");
            Assert.Greater(bomber.BomberFuseRemaining, 0f, "引信倒计时进行中");
            Assert.LessOrEqual(bomber.BomberFuseRemaining, Enemy.BomberFuseTime);
            Assert.AreEqual(100f, p.Health.currentHp, 0.01f, "贴附瞬间不造成伤害（有引信延迟）");

            // 在爆炸点附近放一只高血量怪物（射手站桩不接近玩家），验证自爆也会伤害附近怪物
            Enemy bystander = Enemy.Spawn(EnemyKind.Shooter, new Vector2(attachPos.x + 0.9f, 0f));
            bystander.Health.Init(500f);
            float hp0 = p.Health.currentHp;
            t0 = Time.time;
            while (bomber != null && bomber.IsAlive && Time.time - t0 < 2f) yield return null;
            Assert.IsTrue(bomber == null || !bomber.IsAlive, "引信结束后自爆兵死亡");
            float blast = Enemy.BomberBlastDamage * LevelDatabase.Levels[0].enemyDmgMul;   // v5.2：1-1 伤害倍率 0.85 → 26 × 0.85 = 22.1
            Assert.AreEqual(hp0 - blast, p.Health.currentHp, 0.05f, "爆炸范围内的玩家受到自爆伤害（吃 1-1 伤害倍率 0.85）");
            Assert.AreEqual(500f - blast, bystander.Health.currentHp, 0.05f, "爆炸范围内的怪物同样受到自爆伤害");
            if (bystander != null) bystander.TakeDamage(99999f, DamageSource.Other, 0f);
            yield return null;

            // ---- 场景 2：引信期间把玩家拉开 → 自爆兵留在原地，玩家躲开伤害 ----
            Enemy.DestroyAll();
            yield return null;
            p.Health.Init(100f);
            MovePlayerAway(8f);
            yield return null;
            Enemy bomber2 = Enemy.Spawn(EnemyKind.Bomber, new Vector2(9.5f, 2.5f));
            yield return null;
            t0 = Time.time;
            while (!bomber2.IsBomberAttached && Time.time - t0 < 3f) yield return null;
            Assert.IsTrue(bomber2.IsBomberAttached, "第二只自爆兵同样会贴上玩家");
            float hpBefore = p.Health.currentHp;
            Vector3 stayed = bomber2.transform.position;
            MovePlayerAway(stayed.x - 6f);   // 引信期间离开爆炸范围 6 格
            yield return null;
            Assert.Less(Vector2.Distance(bomber2.transform.position, stayed), 0.1f, "玩家跑开后自爆兵仍停在原位置完成引信");
            t0 = Time.time;
            while (bomber2 != null && bomber2.IsAlive && Time.time - t0 < 2f) yield return null;
            Assert.IsTrue(bomber2 == null || !bomber2.IsAlive || bomber2.BomberExploded, "自爆兵最终引爆");
            Assert.AreEqual(hpBefore, p.Health.currentHp, 0.01f, "引信期间离开爆炸范围即可躲避自爆伤害");
        }

        // ==================================================================
        // 91. 飞行自爆兵出现范围：简单模式仅第三章 / 困难模式所有关卡；第一、二章普通模式与挑战模式不出现
        // ==================================================================
        [UnityTest]
        public IEnumerator Bomber_OnlyInChapter3Normal_OrHardModeAnyLevel()
        {
            yield return Boot();

            // ---- 推进关名册：第一、二章不含自爆兵，第三章包含 ----
            for (int i = 0; i < LevelDatabase.Levels.Length; i++)
            {
                LevelDef lv = LevelDatabase.Levels[i];
                if (lv.type != LevelType.Advance) continue;
                bool has = false;
                foreach (ZoneSpec z in lv.zones) foreach (EnemyKind k in z.roster) if (k == EnemyKind.Bomber) has = true;
                if (lv.chapter >= 2) Assert.IsTrue(has, "第三章推进关名册应出现自爆兵：" + lv.Code);
                else Assert.IsFalse(has, "第一 / 二章推进关名册不应出现自爆兵：" + lv.Code);
            }

            // ---- 防守关与挑战竞技场的出怪池 ----
            MethodInfo pickDefend = typeof(LevelManager).GetMethod("RandomDefendKind", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(pickDefend, "应存在 RandomDefendKind");

            _gm.StartLevel(LevelDatabase.IndexOf(0, 3));   // 1-4 第一章防守
            yield return null;
            for (int i = 0; i < 300; i++)
                Assert.AreNotEqual(EnemyKind.Bomber, (EnemyKind)pickDefend.Invoke(_gm.Level, null), "第一章防守关不应刷出自爆兵");

            _gm.StartLevel(LevelDatabase.IndexOf(1, 3));   // 2-4 第二章防守
            yield return null;
            for (int i = 0; i < 300; i++)
                Assert.AreNotEqual(EnemyKind.Bomber, (EnemyKind)pickDefend.Invoke(_gm.Level, null), "第二章防守关不应刷出自爆兵");

            _gm.StartLevel(LevelDatabase.IndexOf(2, 3));   // 3-4 第三章防守
            yield return null;
            bool defendBomber = false;
            for (int i = 0; i < 300 && !defendBomber; i++)
                if ((EnemyKind)pickDefend.Invoke(_gm.Level, null) == EnemyKind.Bomber) defendBomber = true;
            Assert.IsTrue(defendBomber, "第三章防守关应会刷出自爆兵");

            // 挑战模式（竞技场算第二章数据且不能开困难模式）不出现自爆兵
            _gm.StartHighScore();
            yield return null;
            for (int i = 0; i < 300; i++)
                Assert.AreNotEqual(EnemyKind.Bomber, (EnemyKind)pickDefend.Invoke(_gm.Level, null), "挑战模式不应刷出自爆兵");
            Assert.IsFalse(Enemy.BomberAllowedNow, "挑战模式不允许自爆兵");

            // ---- 首领召唤：2-7（第二章普通）不召唤，3-7（第三章普通）召唤 1 只 ----
            _gm.StartLevel(LevelDatabase.IndexOf(1, 6));   // 2-7
            yield return null;
            Enemy boss2 = Enemy.Boss;
            PlayerController p = PlayerController.Instance;
            SetPrivateField(boss2, "_bossActionStep", 3);   // 下一招 = 召唤爪牙
            SetPrivateField(boss2, "_bossAtkCd", 0f);
            float t0 = Time.time;
            while (!boss2.BossUsedSummon && Time.time - t0 < 3f) { p.Health.Heal(100f); yield return null; }
            Assert.IsTrue(boss2.BossUsedSummon, "第二章首领应完成召唤");
            int bombers2 = 0;
            for (int i = 0; i < Enemy.All.Count; i++) if (Enemy.All[i] != null && Enemy.All[i].IsBomber) bombers2++;
            Assert.AreEqual(0, bombers2, "第二章（普通模式）首领不应召唤自爆兵");

            _gm.StartLevel(LevelDatabase.IndexOf(2, 6));   // 3-7 第三章
            yield return null;
            Enemy boss3 = Enemy.Boss;
            p = PlayerController.Instance;
            SetPrivateField(boss3, "_bossActionStep", 3);
            SetPrivateField(boss3, "_bossAtkCd", 0f);
            t0 = Time.time;
            while (!boss3.BossUsedSummon && Time.time - t0 < 3f) { p.Health.Heal(100f); yield return null; }
            Assert.IsTrue(boss3.BossUsedSummon, "第三章首领应完成召唤");
            int bombers3 = 0;
            for (int i = 0; i < Enemy.All.Count; i++) if (Enemy.All[i] != null && Enemy.All[i].IsBomber) bombers3++;
            Assert.AreEqual(1, bombers3, "第三章首领召唤应混入 1 只自爆兵");

            // ---- 困难模式：所有关卡（含第一章）都允许，首领也会召唤 ----
            MetaProgress meta = _gm.Meta;
            for (int i = 0; i < MetaProgress.LevelCount; i++) meta.MarkCleared(i);
            Assert.IsTrue(meta.ToggleHardMode());
            Assert.IsTrue(meta.HardModeActive);

            _gm.StartLevel(LevelDatabase.IndexOf(0, 3));   // 1-4 困难
            yield return null;
            Assert.IsTrue(_gm.Level.HardMode, "应为困难模式");
            bool hardBomber = false;
            for (int i = 0; i < 300 && !hardBomber; i++)
                if ((EnemyKind)pickDefend.Invoke(_gm.Level, null) == EnemyKind.Bomber) hardBomber = true;
            Assert.IsTrue(hardBomber, "困难模式第一章节防守关也应刷出自爆兵");

            _gm.StartLevel(LevelDatabase.IndexOf(0, 6));   // 1-7 困难首领
            yield return null;
            Enemy bossH = Enemy.Boss;
            p = PlayerController.Instance;
            SetPrivateField(bossH, "_bossActionStep", 3);
            SetPrivateField(bossH, "_bossAtkCd", 0f);
            t0 = Time.time;
            while (!bossH.BossUsedSummon && Time.time - t0 < 3f) { p.Health.Heal(100f); yield return null; }
            Assert.IsTrue(bossH.BossUsedSummon, "困难模式第一章首领应完成召唤");
            int bombersH = 0;
            for (int i = 0; i < Enemy.All.Count; i++) if (Enemy.All[i] != null && Enemy.All[i].IsBomber) bombersH++;
            Assert.AreEqual(1, bombersH, "困难模式第一章首领召唤应混入 1 只自爆兵");
        }

        // ==================================================================
        // 92. 生存模式压力测试：同屏上限 / 血量与伤害软上限 / 高波次组合（飞行远程兵 + 自爆兵）长时间运行不失控
        // ==================================================================
        [UnityTest]
        public IEnumerator Survival_LongRun_CapsAndComposition_StayBounded()
        {
            // ---- 纯规则：同屏上限与软上限 ----
            Assert.GreaterOrEqual(LevelManager.SurvivalMaxAliveCap, 35, "同屏敌人上限应在 35~40 左右");
            Assert.LessOrEqual(LevelManager.SurvivalMaxAliveCap, 40);
            Assert.AreEqual(14, LevelManager.SurvivalAliveCap(1), "第 1 波同屏上限 14");
            Assert.AreEqual(20, LevelManager.SurvivalAliveCap(4), "第 4 波同屏上限 20");
            Assert.AreEqual(LevelManager.SurvivalMaxAliveCap, LevelManager.SurvivalAliveCap(12), "第 12 波达到同屏上限");
            Assert.AreEqual(LevelManager.SurvivalMaxAliveCap, LevelManager.SurvivalAliveCap(20), "第 20 波同屏上限不再增长");
            Assert.AreEqual(LevelManager.SurvivalMaxAliveCap, LevelManager.SurvivalAliveCap(999), "任意高波次同屏上限都不超过封顶值");
            Assert.Less(LevelManager.SurvivalAliveCap(20), 54, "第 20 波同屏上限不再是无上限的 54");

            Assert.AreEqual(1f, LevelManager.SurvivalHpMultiplier(1), 0.0001f, "第 1 波血量倍率 1");
            Assert.AreEqual(1f, LevelManager.SurvivalDmgMultiplier(1), 0.0001f, "第 1 波伤害倍率 1");
            for (int w = 2; w <= 200; w++)
            {
                if (w <= 60)
                {
                    Assert.Greater(LevelManager.SurvivalHpMultiplier(w), LevelManager.SurvivalHpMultiplier(w - 1), "血量倍率随波次单调递增（波 " + w + "）");
                    Assert.Greater(LevelManager.SurvivalDmgMultiplier(w), LevelManager.SurvivalDmgMultiplier(w - 1), "伤害倍率随波次单调递增（波 " + w + "）");
                }
                else
                {
                    // 极高波次受 float 精度限制会贴到软上限不再变化，但绝不下降
                    Assert.GreaterOrEqual(LevelManager.SurvivalHpMultiplier(w), LevelManager.SurvivalHpMultiplier(w - 1), "血量倍率不下降（波 " + w + "）");
                    Assert.GreaterOrEqual(LevelManager.SurvivalDmgMultiplier(w), LevelManager.SurvivalDmgMultiplier(w - 1), "伤害倍率不下降（波 " + w + "）");
                }
                Assert.Less(LevelManager.SurvivalHpMultiplier(w), LevelManager.SurvivalHpCap, "血量倍率不超过软上限（波 " + w + "）");
                Assert.Less(LevelManager.SurvivalDmgMultiplier(w), LevelManager.SurvivalDmgCap, "伤害倍率不超过软上限（波 " + w + "）");
            }
            Assert.Greater(LevelManager.SurvivalHpMultiplier(20), 2.2f, "第 20 波血量倍率仍明显高于初始");
            Assert.Less(LevelManager.SurvivalHpMultiplier(20), 3.28f, "第 20 波血量倍率低于旧版无上限线性值 3.28");
            Assert.Less(LevelManager.SurvivalDmgMultiplier(20), 2.52f, "第 20 波伤害倍率低于旧版无上限线性值 2.52");
            Assert.Less(LevelManager.SurvivalHpMultiplier(200), LevelManager.SurvivalHpCap, "第 200 波仍不越过血量软上限");
            Assert.Greater(LevelManager.SurvivalHpMultiplier(200), LevelManager.SurvivalHpCap - 0.05f, "高波次血量倍率贴近但不超过软上限");
            Assert.GreaterOrEqual(LevelManager.SurvivalIntervalScale(1), LevelManager.SurvivalMinIntervalScale);
            Assert.AreEqual(LevelManager.SurvivalMinIntervalScale, LevelManager.SurvivalIntervalScale(50), 0.0001f, "出怪间隔缩放有下限 0.55");

            // 每波保底混入飞行远程兵（飞行怪）与飞行自爆兵，且数量有封顶
            for (int w = 1; w <= 60; w++)
            {
                int f, b;
                LevelManager.SurvivalWaveEscort(w, out f, out b);
                Assert.GreaterOrEqual(f, 1, "第 " + w + " 波至少保底 1 只飞行远程兵");
                Assert.GreaterOrEqual(b, 1, "第 " + w + " 波至少保底 1 只飞行自爆兵");
                Assert.LessOrEqual(f, LevelManager.SurvivalEscortFlyerMax);
                Assert.LessOrEqual(b, LevelManager.SurvivalEscortBomberMax);
            }
            int f1, b1, f20, b20;
            LevelManager.SurvivalWaveEscort(1, out f1, out b1);
            LevelManager.SurvivalWaveEscort(20, out f20, out b20);
            Assert.Greater(f20 + b20, f1 + b1, "高波次保底混入的飞行单位更多");

            // ---- 运行时：一路推到高波次，逐帧检查同屏数量与数值上限 ----
            yield return Boot();
            _gm.StartSurvival();
            yield return null;
            LevelManager level = _gm.Level;
            PlayerController p = PlayerController.Instance;
            p.Health.Init(100000f);   // 长时间压力测试：把血量拉高避免中途死亡
            MovePlayerAway(level.Def.playerStart.x + LevelManager.SpawnUnlockDistance + 0.3f);
            yield return null;
            Assert.IsTrue(level.SpawnsUnlocked);

            HashSet<EnemyKind> seenKinds = new HashSet<EnemyKind>();
            int maxAlive = 0;
            // 逐波推进到第 30 波（每波停 1 帧，触发每波开场保底混入）
            for (int w = 2; w <= 30; w++)
            {
                SetPrivateField(level, "_surviveTimer", (w - 1) * 15f + 0.05f);
                yield return null;
                p.Health.Heal(100000f);
                Assert.AreEqual(w, level.SurvivalWave, "应推进到第 " + w + " 波");
                Assert.LessOrEqual(Enemy.All.Count, LevelManager.SurvivalAliveCap(w), "第 " + w + " 波同屏敌人不超过上限");
                Assert.LessOrEqual(Enemy.All.Count, LevelManager.SurvivalMaxAliveCap, "任何时刻同屏敌人不超过封顶值");
                maxAlive = Mathf.Max(maxAlive, Enemy.All.Count);
                for (int i = 0; i < Enemy.All.Count; i++) if (Enemy.All[i] != null) seenKinds.Add(Enemy.All[i].Kind);
            }
            // v5.0：保底飞行单位排队错开出场——等队列出场后再收集一次种类
            float escortWait = Time.time + 3f;
            while (level.PendingSpawnQueueCount > 0 && Time.time < escortWait)
            {
                p.Health.Heal(100000f);
                yield return null;
                for (int i = 0; i < Enemy.All.Count; i++) if (Enemy.All[i] != null) seenKinds.Add(Enemy.All[i].Kind);
            }
            for (int i = 0; i < Enemy.All.Count; i++) if (Enemy.All[i] != null) seenKinds.Add(Enemy.All[i].Kind);
            Assert.IsTrue(seenKinds.Contains(EnemyKind.Flyer), "生存模式应出现飞行远程兵（飞行怪）");
            Assert.IsTrue(seenKinds.Contains(EnemyKind.Bomber), "生存模式应出现飞行自爆兵");
            Assert.AreEqual(LevelManager.SurvivalHpMultiplier(30), level.RuntimeEnemyHpMul, 0.0001f, "第 30 波运行时血量倍率 = 软上限公式");
            Assert.AreEqual(LevelManager.SurvivalDmgMultiplier(30), level.RuntimeEnemyDmgMul, 0.0001f, "第 30 波运行时伤害倍率 = 软上限公式");

            // 第 30 波真实跑 8 秒：持续出怪期间同屏数量始终不超过上限
            float t0 = Time.time;
            while (Time.time - t0 < 8f)
            {
                p.Health.Heal(100000f);
                yield return null;
                Assert.LessOrEqual(Enemy.All.Count, LevelManager.SurvivalMaxAliveCap, "持续出怪时同屏敌人不超过 " + LevelManager.SurvivalMaxAliveCap + "（实际 " + Enemy.All.Count + "）");
                Assert.LessOrEqual(Enemy.All.Count, LevelManager.SurvivalAliveCap(level.SurvivalWave), "同屏敌人不超过当前波次上限");
                maxAlive = Mathf.Max(maxAlive, Enemy.All.Count);
                for (int i = 0; i < Enemy.All.Count; i++) if (Enemy.All[i] != null) seenKinds.Add(Enemy.All[i].Kind);
            }
            Assert.Greater(maxAlive, 10, "第 30 波应有足够多敌人形成压力（峰值 " + maxAlive + "）");
            Assert.IsTrue(seenKinds.Contains(EnemyKind.Bomber) && seenKinds.Contains(EnemyKind.Flyer), "高波次应持续混有飞行自爆兵与飞行远程兵");
            Assert.IsTrue(seenKinds.Contains(EnemyKind.Rusher) || seenKinds.Contains(EnemyKind.Shooter) || seenKinds.Contains(EnemyKind.Shield), "高波次仍保留地面敌人基本盘");

            // 跳到第 100 波再跑 4 秒：数值仍被软上限压住，同屏数量仍不超上限，怪物血量不超过 基础 × 软上限
            SetPrivateField(level, "_surviveTimer", 99 * 15f + 0.05f);
            yield return null;
            Assert.AreEqual(100, level.SurvivalWave);
            Assert.Less(level.RuntimeEnemyHpMul, LevelManager.SurvivalHpCap, "第 100 波血量倍率不超过软上限");
            Assert.Less(level.RuntimeEnemyDmgMul, LevelManager.SurvivalDmgCap, "第 100 波伤害倍率不超过软上限");
            Assert.Less(level.RuntimeEnemyHpMul, 3.28f, "第 100 波血量倍率远低于旧版无上限（旧版约 12.9）");
            t0 = Time.time;
            while (Time.time - t0 < 4f)
            {
                p.Health.Heal(100000f);
                yield return null;
                Assert.LessOrEqual(Enemy.All.Count, LevelManager.SurvivalMaxAliveCap, "第 100 波同屏敌人仍不超过封顶值");
                Assert.LessOrEqual(Enemy.All.Count, LevelManager.SurvivalAliveCap(level.SurvivalWave));
            }
            for (int i = 0; i < Enemy.All.Count; i++)
            {
                Enemy e = Enemy.All[i];
                if (e == null || e.Kind == EnemyKind.Boss) continue;
                float baseHp = e.Kind == EnemyKind.Shield ? Enemy.ShieldBaseHp
                              : e.Kind == EnemyKind.Shooter ? Enemy.ShooterBaseHp
                              : e.Kind == EnemyKind.Flyer ? Enemy.FlyerBaseHp
                              : e.Kind == EnemyKind.Bomber ? Enemy.BomberBaseHp : Enemy.RusherBaseHp;
                Assert.LessOrEqual(e.Health.maxHp, baseHp * LevelManager.SurvivalHpCap + 0.01f, "第 100 波怪物血量不超过 基础血量 × 血量软上限");
            }
            Assert.AreEqual(100, level.SurvivalWave, "高波次运行稳定，无异常中断");
        }

        // ==================================================================
        // 93. 范围碰撞缓存溢出兜底：爆炸范围内 Collider 数量超过固定缓冲区容量时，仍结算全部目标
        // ==================================================================
        [UnityTest]
        public IEnumerator Projectile_OverlapBufferOverflow_StillHitsAllTargets()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            MovePlayerAway(3f);
            Enemy.DestroyAll();
            yield return null;

            // 小规模：不触发溢出回退
            Projectile.ResetOverlapStats();
            Enemy smallA = Enemy.Spawn(EnemyKind.Shield, new Vector2(12f, 0f));
            Enemy smallB = Enemy.Spawn(EnemyKind.Shield, new Vector2(12.4f, 0f));
            smallA.Health.Init(1000f);
            smallB.Health.Init(1000f);
            Projectile.DealExplosion(new Vector2(12.2f, 0.6f), 2.5f, 10f, ProjectileKind.Shell, false, null, false);
            Assert.AreEqual(0, Projectile.OverlapOverflowCount, "目标未超过缓冲区容量时不触发溢出回退");
            Assert.AreEqual(990f, smallA.Health.currentHp, 0.01f);
            Assert.AreEqual(990f, smallB.Health.currentHp, 0.01f);
            Enemy.DestroyAll();
            yield return null;

            // 大规模：同一点重叠的敌人数量超过 ExplodeBuffer 容量（模拟高波次密集怪群）
            int total = Projectile.ExplodeBufferSize + 16;
            Assert.Greater(Projectile.ExplodeBufferSize, 48, "爆炸缓冲区容量已提高（原 48）");
            Enemy[] crowd = new Enemy[total];
            for (int i = 0; i < total; i++)
            {
                crowd[i] = Enemy.Spawn(EnemyKind.Shield, new Vector2(12f + (i % 4) * 0.05f, 0f));
                crowd[i].Health.Init(1000f);
            }
            yield return null;
            Assert.AreEqual(total, Enemy.All.Count, "测试怪群数量正确");

            // 1) 普通爆炸（火炮 / 炸药 / 二次爆破共用）：全部目标都应被结算
            Projectile.ResetOverlapStats();
            Projectile.DealExplosion(new Vector2(12f, 0.6f), 2.6f, 10f, ProjectileKind.Shell, false, null, false);
            Assert.GreaterOrEqual(Projectile.OverlapOverflowCount, 1, "超过缓冲区容量时应触发溢出回退");
            int hitCount = 0;
            for (int i = 0; i < total; i++)
                if (crowd[i] != null && crowd[i].Health.currentHp <= 990.01f) hitCount++;
            Assert.AreEqual(total, hitCount, "溢出时爆炸仍应结算全部 " + total + " 个目标（不会只结算缓冲区里的前 " + Projectile.ExplodeBufferSize + " 个）");

            // 2) 烟花炮范围结算：同样不应漏掉目标
            for (int i = 0; i < total; i++) if (crowd[i] != null) crowd[i].Health.Init(1000f);
            int before = Projectile.OverlapOverflowCount;
            int fwHits = Projectile.DealFireworkBlast(new Vector2(12f, 0.6f), 2.6f, 10f, false, null);
            Assert.Greater(Projectile.OverlapOverflowCount, before, "烟花炮范围结算溢出时同样回退全量查询");
            Assert.AreEqual(total, fwHits, "烟花炮范围结算应命中全部 " + total + " 个目标");
            Enemy.DestroyAll();
            yield return null;
        }

        // ==================================================================
        // 94. 稳定武器 / 法术 ID：旧存档按数组下标存储解锁、等级与装备，映射顺序必须保持不变
        // ==================================================================
        [Test]
        public void WeaponAndSpellStableIds_AreLocked_ForSaveCompatibility()
        {
            // 武器：下标 ↔ 稳定 id 一一对应，数量与 MetaProgress.WeaponCount 一致（旧存档数组长度）
            Assert.AreEqual(MetaProgress.WeaponCount, WeaponDatabase.Guns.Length, "武器数量与存档数组长度一致");
            Assert.AreEqual(MetaProgress.WeaponCount, WeaponDatabase.StableIds.Length, "稳定 ID 表覆盖全部武器");
            CollectionAssert.AllItemsAreUnique(WeaponDatabase.StableIds, "武器稳定 ID 不能重复");
            for (int i = 0; i < WeaponDatabase.Guns.Length; i++)
            {
                Assert.AreEqual(WeaponDatabase.StableIds[i], WeaponDatabase.Guns[i].id, "第 " + i + " 把武器 id 必须保持稳定（新增武器只能追加到末尾）");
                Assert.AreEqual(i, WeaponDatabase.IndexOfId(WeaponDatabase.StableIds[i]), "按稳定 ID 应能查回原下标");
                Assert.AreEqual(WeaponDatabase.StableIds[i], WeaponDatabase.IdAt(i), "下标应取回稳定 ID");
            }
            Assert.AreEqual(-1, WeaponDatabase.IndexOfId("not_a_weapon"), "未知 ID 返回 -1");
            Assert.AreEqual("", WeaponDatabase.IdAt(99), "越界下标返回空字符串");

            // 法术：数组顺序与 SpellId 枚举值一一对应（枚举值即存档下标，不能重排）
            Assert.AreEqual(MetaProgress.SpellCount, SpellDatabase.Spells.Length, "法术数量与存档数组长度一致");
            for (int i = 0; i < SpellDatabase.Spells.Length; i++)
            {
                Assert.AreEqual((SpellId)i, SpellDatabase.Spells[i].id, "第 " + i + " 个法术的枚举值必须保持稳定");
            }
        }

        // ==================================================================
        // 95. 真实武器数据下的装填规则：已用子弹数不同 → 装填时长不同（剩余越多越短）；
        //     打空 = 整匣时长；有剩余子弹时装填中可开火（取消装填并使用余弹）
        // ==================================================================
        [Test]
        public void RealWeapons_ReloadDuration_ScalesWithUsedBullets_AndPartialFire()
        {
            foreach (WeaponDef def in WeaponDatabase.Guns)
            {
                Assert.Greater(def.magSize, 0, def.id + " 弹匣应为正");
                if (def.noReload)
                {
                    // v5.7：弓箭取消装填时间限制（无限弹药、无需装填），不参与装填时长公式校验
                    Assert.AreEqual("bow", def.id, "当前版本仅弓箭为无限弹药 / 无装填");
                    Assert.AreEqual(0f, def.reloadTime, 0.0001f, "无装填武器不设整匣装填时间");
                    continue;
                }
                Assert.Greater(def.reloadTime, 0f, def.id + " 整匣装填时间应为正");

                // 已用 1..满弹匣：装填时长严格递增，满弹匣（打空补满）= reloadTime
                float prev = 0f;
                for (int used = 1; used <= def.magSize; used++)
                {
                    float d = WeaponRuntime.ReloadDuration(def, def.magSize, used);
                    Assert.Greater(d, prev, def.id + "：已用 " + used + " 发应比已用 " + (used - 1) + " 发装填更久（剩余越少越久）");
                    prev = d;
                }
                Assert.AreEqual(def.reloadTime, WeaponRuntime.ReloadDuration(def, def.magSize, def.magSize), 0.0001f, def.id + "：打空补满 = 整匣装填时间");
                if (def.magSize > 1)
                    Assert.Less(WeaponRuntime.ReloadDuration(def, def.magSize, 1), def.reloadTime, def.id + "：只剩 1 发未用（用掉 1 发）时装填应短于整匣");
                else
                    Assert.AreEqual(def.reloadTime, WeaponRuntime.ReloadDuration(def, def.magSize, 1), 0.0001f, def.id + "：单发武器装填 = 整匣时间");
            }

            // 真实武器实例：火枪 6 发、整匣 0.75 秒 → 用 1 发 0.125 秒、用 5 发 0.625 秒、打空 0.75 秒
            WeaponDef musket = WeaponDatabase.ById("musket");
            WeaponRuntime w = new WeaponRuntime(musket);
            Assert.AreEqual(0.75f, musket.reloadTime, 0.0001f);
            Assert.IsTrue(w.TryFire());                          // 用 1 发 → 余 5
            w.Tick(musket.fireInterval);                         // 射击冷却结束（0.3s < 停火延迟 0.4s，不会自动装填）
            Assert.IsFalse(w.IsReloading);
            w.ForceReload();
            Assert.IsTrue(w.IsReloading);
            Assert.AreEqual(1, w.ReloadBullets);
            Assert.AreEqual(0.75f * 1f / 6f, w.ReloadTotal, 0.0001f, "火枪用 1 发：装填 0.125 秒");
            Assert.IsTrue(w.CanFire, "装填中还有 5 发余弹 → 可开火");

            // 装填中开火：消耗剩余子弹并取消装填；连续使用余弹直到打空 → 立刻进入整匣装填
            int fired = 1;
            while (w.Ammo > 0)
            {
                if (w.Ammo == 1)
                {
                    // 最后一发之前手动装填一次（用 5 发 → 0.625 秒），验证「装填中打出最后一发 → 立刻整匣装填」
                    w.ForceReload();
                    Assert.IsTrue(w.IsReloading);
                    Assert.AreEqual(0.75f * 5f / 6f, w.ReloadTotal, 0.0001f, "火枪用 5 发：装填 0.625 秒");
                }
                Assert.IsTrue(w.CanFire, "余弹 " + w.Ammo + " 发时应可开火（装填中亦可）");
                Assert.IsTrue(w.TryFire(), "第 " + (fired + 1) + " 发开火成功");
                fired++;
                if (w.Ammo > 0) w.Tick(musket.fireInterval);   // 等冷却；0.3s < 停火延迟 0.4s，不会自动装填
            }
            Assert.AreEqual(musket.magSize, fired, "打空全部 6 发");
            Assert.AreEqual(0, w.Ammo);
            Assert.IsTrue(w.IsReloading, "打空后立刻进入整匣装填");
            Assert.AreEqual(musket.magSize, w.ReloadBullets);
            Assert.AreEqual(musket.reloadTime, w.ReloadTotal, 0.0001f, "整匣装填 0.75 秒");
            Assert.IsFalse(w.CanFire, "空仓装填中不能开火");
        }

        // ==================================================================
        // 96. 所有关卡：最左 / 最右地面向关卡边界外延伸（关卡两端没有会掉下去的缺口），
        //     推进关也有边界挡板，玩家不会因为太靠左或太靠右掉出地图
        // ==================================================================
        [Test]
        public void AllLevels_OuterGroundExtendsBeyondBounds_NoEdgeGap()
        {
            List<LevelDef> defs = new List<LevelDef>(LevelDatabase.Levels);
            defs.Add(LevelDatabase.CreateChallengeArena("高分挑战", 300f, 14));
            defs.Add(LevelDatabase.CreateChallengeArena("生存模式", 9999f, 14));

            foreach (LevelDef def in defs)
            {
                float leftMost = float.MaxValue;
                float rightMost = float.MinValue;
                foreach (PlatformSpec p in def.platforms)
                {
                    if (p.oneWay || p.breakable || p.height <= 5f) continue;   // 只看最下层实心地面
                    leftMost = Mathf.Min(leftMost, p.x - p.width * 0.5f);
                    rightMost = Mathf.Max(rightMost, p.x + p.width * 0.5f);
                }
                Assert.Less(leftMost, float.MaxValue, def.name + " 应有最下层地面");
                Assert.LessOrEqual(leftMost, -2f, def.name + "：最左侧地面应向关卡左边界外延伸，不能留下会掉下去的缺口");
                Assert.GreaterOrEqual(rightMost, def.width + 2f, def.name + "：最右侧地面应向关卡右边界外延伸，不能留下会掉下去的缺口");
            }
        }

        [UnityTest]
        public IEnumerator AdvanceLevel_BoundaryWalls_KeepPlayerInside()
        {
            yield return Boot();
            int idx = LevelDatabase.IndexOf(0, 1);   // 1-2 推进关
            LevelDef def = LevelDatabase.Levels[idx];
            // 推进关走到 finishX 就通关（finishX 在右边界内侧 1.5 格），测试右边界挡板时先把终点挪到边界外，
            // 避免刚把角色放到右侧就触发通关；测试结束还原
            float savedFinishX = def.finishX;
            def.finishX = def.width + 10f;
            try
            {
                _gm.StartLevel(idx);
                yield return null;
                Assert.AreEqual(LevelType.Advance, _gm.Level.Def.type);
                _gm.Level.CancelPendingSpawns();          // 不刷怪，避免战区锁定影响边界测试
                PlayerController p = PlayerController.Instance;
                Rigidbody2D prb = p.GetComponent<Rigidbody2D>();

                // 左边界：贴着左边缘一直往左推
                p.transform.position = new Vector3(0.45f, 0.63f, 0f);
                prb.SetVelocity(Vector2.zero);
                float t0 = Time.time;
                while (Time.time - t0 < 0.7f)
                {
                    p.Health.Heal(100f);
                    prb.SetVelocity(new Vector2(-6f, prb.GetVelocity().y));
                    yield return null;
                }
                Assert.Greater(p.transform.position.x, 0.2f, "推进关左侧应有边界挡板，玩家不能走出关卡左边界");
                Assert.Greater(p.transform.position.y, -0.3f, "玩家不应从左侧掉下去");
                Assert.IsFalse(p.Health.IsDead, "玩家不应因太靠左而死亡");
                Assert.AreEqual(GameState.Playing, _gm.State, "玩家不应因掉出地图导致关卡失败");

                // 右边界：贴着右边缘一直往右推
                p.transform.position = new Vector3(def.width - 0.45f, 0.63f, 0f);
                prb.SetVelocity(Vector2.zero);
                float t1 = Time.time;
                while (Time.time - t1 < 0.7f)
                {
                    p.Health.Heal(100f);
                    prb.SetVelocity(new Vector2(6f, prb.GetVelocity().y));
                    yield return null;
                }
                Assert.Less(p.transform.position.x, def.width - 0.2f, "推进关右侧应有边界挡板，玩家不能走出关卡右边界");
                Assert.Greater(p.transform.position.y, -0.3f, "玩家不应从右侧掉下去");
                Assert.IsFalse(p.Health.IsDead, "玩家不应因太靠右而死亡");
                Assert.AreEqual(GameState.Playing, _gm.State, "玩家不应因掉出地图导致关卡失败");
            }
            finally
            {
                def.finishX = savedFinishX;
            }
        }

        // ==================================================================
        // 97. v4.7 存档：拾取资源只标脏（延迟批量保存），关键操作立即写盘
        // ==================================================================
        [UnityTest]
        public IEnumerator SaveSystem_DeferredBatchSave_PickupsCoalesce_KeyActionsFlush()
        {
            yield return Boot();
            SaveSystem.ResetWriteStats();

            // 连续拾取：只标脏，不立即写盘
            _gm.AddMaterials(5);
            _gm.AddWeaponShards(2);
            _gm.AddSpellShards(1);
            _gm.AddMaterials(3);
            Assert.AreEqual(0, SaveSystem.SaveWriteCount, "拾取资源不应每次都写盘");
            Assert.IsTrue(SaveSystem.HasPendingSave, "拾取后应有待写脏数据");

            // 延迟未到：不写盘
            SaveSystem.Tick(Time.unscaledTime + 0.5f);
            Assert.AreEqual(0, SaveSystem.SaveWriteCount, "未到延迟时间不写盘");

            // 延迟到点：多次拾取合并为一次写盘
            SaveSystem.Tick(Time.unscaledTime + SaveSystem.DeferredSaveDelay + 0.1f);
            Assert.AreEqual(1, SaveSystem.SaveWriteCount, "延迟到点后合并为一次写盘");
            Assert.IsFalse(SaveSystem.HasPendingSave, "写盘后清除待写标记");
            Assert.AreEqual(8, SaveSystem.Load().materials, "批量写盘后强化石已落盘");
            Assert.AreEqual(2, SaveSystem.Load().weaponShards, "武器碎片已落盘");
            Assert.AreEqual(1, SaveSystem.Load().spellShards, "法术碎片已落盘");

            // 强制保存点 1：购买升级立即写盘
            _gm.Meta.weaponShards = 100;
            _gm.Meta.materials = 1000;
            int w1 = SaveSystem.SaveWriteCount;
            Assert.IsTrue(_gm.UpgradeWeapon(0), "升级武器成功");
            Assert.AreEqual(1, SaveSystem.SaveWriteCount - w1, "购买升级应立即保存");
            Assert.IsFalse(SaveSystem.HasPendingSave, "立即保存后不残留待写标记");

            // 强制保存点 2：装备更换立即写盘
            _gm.RequestLevel(0);
            yield return null;
            Assert.AreEqual(GameState.Prepare, _gm.State);
            int w2 = SaveSystem.SaveWriteCount;
            Assert.IsTrue(_gm.TogglePrepWeapon(1), "准备界面切换武器栏位");
            Assert.AreEqual(1, SaveSystem.SaveWriteCount - w2, "装备更换应立即保存");

            // 强制保存点 3：返回主菜单时把未落盘的脏数据写掉
            _gm.AddMaterials(7);
            Assert.IsTrue(SaveSystem.HasPendingSave);
            int w3 = SaveSystem.SaveWriteCount;
            _gm.EnterMainMenu();
            yield return null;
            Assert.AreEqual(1, SaveSystem.SaveWriteCount - w3, "返回主菜单应立即落盘待写数据");
            Assert.IsFalse(SaveSystem.HasPendingSave);
            Assert.AreEqual(999, SaveSystem.Load().materials, "返回主菜单后最新资源已保存（1000 − 升级 8 + 拾取 7）");
        }

        // ==================================================================
        // 98. v4.7 战斗状态：余烬灼烧与烟花炮百分比灼烧相互独立、可同时生效；死亡 / 离场清空状态
        // ==================================================================
        [UnityTest]
        public IEnumerator EnemyStatus_BurnStatesIndependent_AndClearedOnDeath()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            Enemy e = Enemy.Spawn(EnemyKind.Shooter, new Vector2(14f, 0f));
            e.Health.Init(1000f);
            yield return null;

            // 余烬灼烧：3 秒共 60（每秒 20 → 每 0.5 秒 10）
            e.ApplyBurn(60f, 3f);
            Assert.IsTrue(e.IsEmberBurning, "余烬灼烧生效");
            Assert.IsFalse(e.IsFireworkBurning, "未施加烟花炮灼烧");
            Assert.IsTrue(e.IsBurning, "任意一种灼烧生效时 IsBurning 为 true");

            // 再施加烟花炮百分比灼烧（每秒 5% 最大生命 = 50 → 每 0.5 秒 25）：不得覆盖余烬灼烧
            e.ApplyMaxHpBurn(Enemy.FireworkBurnMaxHpPerSec, Enemy.FireworkBurnDuration);
            Assert.IsTrue(e.IsEmberBurning, "烟花炮灼烧不应覆盖余烬灼烧");
            Assert.IsTrue(e.IsFireworkBurning, "烟花炮灼烧生效");
            Assert.AreEqual(0.05f, e.BurnMaxHpPerSec, 0.0001f);

            yield return new WaitForSeconds(0.62f);
            float lost = 1000f - e.Health.currentHp;
            Assert.Greater(lost, 34f, "两种灼烧应同时结算（余烬 10 + 烟花炮 25 = 35）");
            Assert.Less(lost, 36.5f, "两种灼烧各只结算一跳");

            // 再次施加余烬灼烧：不得清掉烟花炮灼烧
            e.ApplyBurn(30f, 3f);
            Assert.IsTrue(e.IsFireworkBurning, "余烬灼烧不应覆盖烟花炮灼烧");
            Assert.IsTrue(e.IsEmberBurning);

            // 减速 / 冰冻叠加规则：取更强 / 更久，不叠加倍率
            e.ApplySlow(1f, 0.65f);
            e.ApplySlow(2f, 0.5f);
            Assert.AreEqual(0.5f, e.SlowFactor, 0.0001f, "减速取更强的一档");
            Assert.AreEqual(2f, e.SlowRemaining, 0.02f, "减速取更长的剩余时间");
            e.ApplyFreeze(1f);
            e.ApplyFreeze(2f);
            Assert.AreEqual(2f, e.FreezeRemaining, 0.03f, "冰冻取最长剩余时间");

            // 离场（销毁）时状态清空
            Enemy.DestroyAll();
            yield return null;
            Assert.IsFalse(e.IsBurning, "离场后灼烧状态应清空");
            Assert.IsFalse(e.IsEmberBurning && e.IsFireworkBurning, "离场后两种灼烧都应清空");
            Assert.IsFalse(e.IsFrozen, "离场后冰冻状态应清空");
            Assert.IsFalse(e.IsSlowed, "离场后减速状态应清空");
        }

        // ==================================================================
        // 99. v4.7 法术实体：岩土山最多 2 个（移除最早生成）、毒云只保留 1 团且满级 1.6 倍、
        //     Boss 冰冻固定 0.9 秒、玩家死亡时清理法术实体
        // ==================================================================
        [UnityTest]
        public IEnumerator Spells_RockMaxTwo_PoisonSingleCloud_Ramp16_BossFreeze_AndCleanupOnDeath()
        {
            yield return Boot();
            yield return StartCleanLevel(0);

            // ---- 岩土山：最多 2 个，第 3 个挤掉最早生成的 ----
            RockWall r1 = RockWall.Spawn(new Vector2(10f, 1.2f), false, 1f);
            yield return null;
            RockWall r2 = RockWall.Spawn(new Vector2(12f, 1.2f), false, 1f);
            yield return null;
            RockWall r3 = RockWall.Spawn(new Vector2(14f, 1.2f), false, 1f);
            yield return null;
            Assert.AreEqual(2, SpellDatabase.RockMaxCount, "岩土山数量上限 2");
            Assert.AreEqual(2, RockWall.All.Count, "同时最多存在 2 个岩土山");
            Assert.IsFalse(RockWall.All.Contains(r1), "超出上限时应移除最早生成的岩土山");
            Assert.IsTrue(RockWall.All.Contains(r2) && RockWall.All.Contains(r3), "保留较新的两个");
            Assert.IsFalse(r1.TauntActive, "被移除的岩土山嘲讽立即失效");
            Assert.AreEqual(r2, RockWall.FindTaunt(r2.Center, 1f), "剩余岩土山仍可嘲讽");
            RockWall.ClearAll();
            yield return null;

            // ---- 毒云：同一时间只保留 1 团（新替换旧），满级增伤上限 1.6 倍 ----
            Assert.AreEqual(1, SpellDatabase.PoisonMaxClouds);
            Assert.AreEqual(1.6f, SpellDatabase.PoisonRampMaxMultiplier, 0.0001f, "毒药满级增伤上限 2 → 1.6 倍");
            Enemy poisonTarget = Enemy.Spawn(EnemyKind.Shooter, new Vector2(14f, 0f));
            poisonTarget.Health.Init(1000f);
            poisonTarget.GetComponent<Rigidbody2D>().bodyType = RigidbodyType2D.Kinematic;
            poisonTarget.transform.position = new Vector3(14f, 0.6f, 0f);
            MovePlayerAway(8f);   // v5.3：玩家站在射手 6 格内（不触发追击 / 不跑出毒云），并屏蔽反击
            SetPrivateField(poisonTarget, "_shootTimer", 999f);
            yield return null;
            PoisonCloud c1 = PoisonCloud.Spawn(new Vector2(14f, 0.6f), 1f, true);
            yield return null;
            PoisonCloud c2 = PoisonCloud.Spawn(new Vector2(14f, 0.6f), 1f, true);
            yield return null;
            Assert.AreEqual(1, PoisonCloud.All.Count, "同时只保留 1 团毒云（毒伤不独立叠加）");
            Assert.IsTrue(PoisonCloud.All.Contains(c2), "保留新毒云");
            Assert.IsFalse(PoisonCloud.All.Contains(c1), "旧毒云被替换");
            yield return new WaitForSeconds(5.2f);
            float poisonDealt = 1000f - poisonTarget.Health.currentHp;
            Assert.Greater(poisonDealt, 100f, "5 秒毒云应造成持续伤害");
            Assert.Less(poisonDealt, 9f * 12f * 1.6f + 2f, "满级增伤不超过 1.6 倍（不会出现旧版 2 倍）");
            PoisonCloud.ClearAll();
            yield return null;

            // ---- Boss 冰冻固定 0.9 秒，普通敌人仍为 2.6 秒 ----
            Enemy boss = Enemy.Spawn(EnemyKind.Boss, new Vector2(34f, 0f));
            Enemy normal = Enemy.Spawn(EnemyKind.Rusher, new Vector2(20f, 0f));
            yield return null;
            boss.ApplyFreeze(SpellDatabase.FrostFreezeDuration);
            normal.ApplyFreeze(SpellDatabase.FrostFreezeDuration);
            Assert.AreEqual(0.9f, boss.FreezeRemaining, 0.06f, "Boss 冰冻固定 0.9 秒");
            Assert.AreEqual(2.6f, normal.FreezeRemaining, 0.06f, "普通敌人冰冻 2.6 秒");
            Assert.Less(boss.FreezeRemaining, 1.0f, "Boss 不会被冰冻超过 1 秒");
            Enemy.DestroyAll();
            yield return null;

            // ---- 玩家死亡：清理不应继续存在的法术实体 ----
            RockWall.Spawn(new Vector2(10f, 1.2f), false, 1f);
            PoisonCloud.Spawn(new Vector2(12f, 0.6f), 1f, false);
            Iceberg.Spawn(new Vector2(14f, 0.1f), 1f, false);
            yield return null;
            Assert.Greater(RockWall.All.Count, 0);
            Assert.Greater(PoisonCloud.All.Count, 0);
            PlayerController p = PlayerController.Instance;
            p.Health.Init(100f);
            p.Health.Kill();
            yield return null;
            yield return null;
            Assert.AreEqual(GameState.Result, _gm.State, "玩家死亡进入结算");
            Assert.AreEqual(0, RockWall.All.Count, "玩家死亡后清理岩土山");
            Assert.AreEqual(0, PoisonCloud.All.Count, "玩家死亡后清理毒云");
            Assert.AreEqual(0, Iceberg.All.Count, "玩家死亡后清理冰山");
        }

        // ==================================================================
        // 100. v4.7 符石与冷却：重复增伤符石递减、护盾上限 30%、击杀减冷却每秒上限、连锁收割次数限制、
        //      烟花炮专属符石「焰爆」与攻击 4 / 6 件联动
        // ==================================================================
        [UnityTest]
        public IEnumerator RuneRules_V47_DuplicateDecay_ShieldCap_KillCdrCap_ChainLimit_And_FireworkRune()
        {
            yield return Boot();
            MetaProgress meta = _gm.Meta;
            UnlockAllStoneSlots(meta);

            // ---- 重复同种增伤符石递减：100% / 70% / 49% ----
            meta.stones.Clear();
            for (int i = 0; i < 3; i++) meta.AddStone(new RuneStone("zhuohen", (int)RuneRarity.Orange, true));
            RuneLoadout lo = meta.BuildLoadout(1);
            float z = RuneDatabase.StoneValue(new RuneStone("zhuohen", (int)RuneRarity.Orange));
            float expect = (z * (1f + 0.7f + 0.49f)) / 100f + 0.08f;   // 含攻击 2 件 +8%
            Assert.AreEqual(expect, lo.DamageBonus, 0.002f, "3 颗橙灼痕按 100% / 70% / 49% 递减叠加");
            Assert.Less(lo.DamageBonus, (z * 3f) / 100f + 0.08f - 0.01f, "递减后明显低于线性相加");

            // ---- 烟花炮专属符石「焰爆」 ----
            Assert.AreEqual(4, RuneDatabase.DefOf("yanbao").weaponIndex, "焰爆绑定烟花炮（下标 4）");
            Assert.AreEqual("焰爆", RuneDatabase.DefOf("yanbao").name);
            meta.stones.Clear();
            meta.AddStone(new RuneStone("yanbao", (int)RuneRarity.Purple, true));
            Assert.AreEqual(0.128f, meta.BuildLoadout(4).WeaponDamageBonus, 0.001f, "紫焰爆：烟花炮伤害 +12.8%");
            Assert.AreEqual(0f, meta.BuildLoadout(1).WeaponDamageBonus, 0.0001f, "拿火枪时焰爆不生效");
            meta.stones.Clear();
            for (int i = 0; i < 4; i++) meta.AddStone(new RuneStone("yanbao", (int)RuneRarity.Purple, true));
            RuneLoadout fw4 = meta.BuildLoadout(4);
            Assert.IsTrue(fw4.Set4(RuneCategory.Attack), "4 紫焰爆 = 攻击 4 件");
            Assert.AreEqual(0.15f, fw4.WeaponFireworkBlastBonus, 0.0001f, "攻击 4 件（烟花炮）：路径爆炸范围 +15%");
            Assert.AreEqual(0f, meta.BuildLoadout(1).WeaponFireworkBlastBonus, 0.0001f, "其它武器不吃烟花炮 4 件强化");
            for (int i = 0; i < 2; i++) meta.AddStone(new RuneStone("yanbao", (int)RuneRarity.Purple, true));
            RuneLoadout fw6 = meta.BuildLoadout(4);
            Assert.IsTrue(fw6.Set6(RuneCategory.Attack), "6 紫焰爆 = 攻击 6 件");

            // ---- 击杀减冷却：每秒返还上限 2.0 秒、连锁收割最多额外触发 2 次 ----
            Assert.AreEqual(2.0f, RuneRuntime.KillCdrPerSecondCap, 0.0001f);
            Assert.AreEqual(2, RuneRuntime.ChainKillMaxExtra);
            SetStones(meta, Fill("shouge", 6), FillInt(3, 6));
            yield return StartCleanLevel(0);
            RuneRuntime rr = RuneRuntime.Instance;
            Assert.IsTrue(rr.Loadout.Set6(RuneCategory.Utility));
            SpellCaster caster = SelectSpell(SpellId.Fireball);
            caster.ResetCooldowns();
            // 6 件功能套带「回响施法」：先消耗掉这次免费施法，再测下一次进入冷却的施法
            Assert.IsTrue(caster.TryCast(new Vector2(10f, 1f)));
            Assert.AreEqual(0f, caster.CooldownRemaining(caster.CurrentIndex), 0.001f, "回响施法：首次施法免冷却");
            yield return null;
            Assert.IsTrue(caster.TryCast(new Vector2(10f, 1f)));
            float cd0 = caster.CooldownRemaining(caster.CurrentIndex);
            Assert.AreEqual(2.0f, cd0, 0.03f, "第二次施法正常进入冷却（火球 2.5 × (1 − 功能 2 件 5% − 功能 4 件 15%) = 2.0 秒）");
            for (int i = 0; i < 4; i++)
            {
                Enemy v = Enemy.Spawn(EnemyKind.Shooter, new Vector2(16f + i * 0.6f, 0f));
                yield return null;
                v.Health.Kill();
                yield return null;
            }
            float reduced = cd0 - caster.CooldownRemaining(caster.CurrentIndex);
            Assert.LessOrEqual(reduced, RuneRuntime.KillCdrPerSecondCap + 0.05f, "1 秒内击杀类减冷却合计不超过 2 秒");
            Assert.AreEqual(RuneRuntime.KillCdrPerSecondCap, reduced, 0.05f, "连续击杀 4 只仍只返还 2 秒冷却");
            Enemy.DestroyAll();
            yield return null;

            // ---- 护盾上限 30% 最大生命（200 血 → 60 上限） ----
            SetStones(meta, new[] { "bilei", "bilei", "bilei", "bilei" }, FillInt(3, 4));
            yield return null;
            PlayerController p = PlayerController.Instance;
            p.Health.Init(200f);
            p.Health.shield = 999f;
            yield return null;
            Assert.AreEqual(60f, p.Health.shield, 0.05f, "护盾总上限 = 最大生命 200 × 30% = 60");
            Assert.AreEqual(60f, rr.EffectiveShieldMax, 0.05f);
        }

        // ==================================================================
        // 101. v4.7 数值口径：玩家移速 / 冲刺无敌、射手间隔、自爆引信、Boss 附加 15%、
        //      烟花炮攻击 6 件「连环爆」二次爆炸
        // ==================================================================
        [UnityTest]
        public IEnumerator V47_NumericTuning_And_FireworkSecondaryBlast()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            Assert.AreEqual(7.5f, p.moveSpeed, 0.0001f, "基础移速保留 7.5");
            Assert.AreEqual(0.75f, p.shootingMoveMultiplier, 0.0001f, "射击移速倍率 0.70 → 0.75");
            Assert.AreEqual(0.82f, p.backpedalMultiplier, 0.0001f, "反向移动倍率 0.78 → 0.82");
            Assert.AreEqual(0.16f, p.dashInvulnerability, 0.0001f, "冲刺无敌 0.15 → 0.16 秒");
            Assert.AreEqual(0.16f, p.dashDuration, 0.0001f, "冲刺持续 0.16 秒");
            Assert.AreEqual(0.45f, p.dashCooldown, 0.0001f, "冲刺冷却 0.45 秒");
            Assert.AreEqual(13.8f, p.jumpSpeed, 0.0001f, "跳跃速度保留 13.8");
            Assert.AreEqual(0.10f, p.coyoteTime, 0.0001f, "土狼时间保留 0.10 秒");
            Assert.AreEqual(0.12f, p.jumpBufferTime, 0.0001f, "跳跃输入缓冲保留 0.12 秒");
            Assert.AreEqual(1.5f, Enemy.ShooterInterval, 0.0001f, "射手攻击间隔 1.35 → 1.5 秒");
            Assert.AreEqual(0.9f, Enemy.BomberFuseTime, 0.0001f, "自爆兵引信 0.8 → 0.9 秒");
            Assert.AreEqual(0.15f, Enemy.BossHitMaxHpBonus, 0.0001f, "Boss 最大生命附加伤害 20% → 15%");

            // ---- 烟花炮攻击 6 件「连环爆」：终点爆炸后再触发一次小型二次爆炸（50% 伤害、60% 范围） ----
            Enemy.DestroyAll();
            yield return null;
            WeaponDef fw = WeaponDatabase.Guns[4];
            float dmg = fw.damage * Projectile.FireworkDamageMul;   // 22
            Vector2 origin = new Vector2(6f, 0.6f);
            Enemy t1 = PinShooter(new Vector2(origin.x + 5f, 0.6f), 1000f);
            yield return null;
            Projectile.Launch(fw, origin, Vector2.right, false, 1f,
                false, false, null, 1f, 1f, false, false, false, false, 1f, true);   // 倒数第二项路径范围 1.0，最后一项 = 连环爆
            yield return new WaitForSeconds(1.2f);
            // v5.3：穿透削减只影响路径穿透伤害；终点爆炸 22 与连环爆二次爆炸（22 × 50% = 11）伤害不变
            float expected = 1000f - dmg - dmg * Projectile.FireworkSecondaryDamageMul;
            Assert.AreEqual(expected, t1.Health.currentHp, 0.6f, "路径 22 + 二次爆炸 11 = 33 伤害（爆炸伤害不变）");

            // 对照：不开连环爆时只有终点爆炸 22
            Enemy.DestroyAll();
            yield return null;
            Enemy t2 = PinShooter(new Vector2(origin.x + 5f, 0.6f), 1000f);
            yield return null;
            Projectile.Launch(fw, origin, Vector2.right, false, 1f,
                false, false, null, 1f, 1f, false, false, false, false, 1f, false);
            yield return new WaitForSeconds(1.2f);
            Assert.AreEqual(1000f - dmg, t2.Health.currentHp, 0.6f, "未开连环爆时只结算终点爆炸");
        }

        // ==================================================================
        // 102. v4.8 地形：高地优势（薄平台 +15% / 可破坏高台 +25% 且装填 −15%），地面平射无加成
        // ==================================================================
        [UnityTest]
        public IEnumerator Terrain_HighGroundBonus_Thin15_High25_Reload15()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            PlayerShooter shooter = PlayerShooter.Instance;
            MethodInfo fire = typeof(PlayerShooter).GetMethod("FireGun", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(fire, "应能反射调用 FireGun");
            WeaponDef musket = WeaponDatabase.Guns[1];

            shooter.SelectSlot(1);   // 切到火枪
            yield return new WaitForSeconds(0.3f);
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();
            foreach (Projectile pj in Object.FindObjectsOfType<Projectile>()) Object.Destroy(pj.gameObject);
            yield return null;

            // ---- 地面平射：无高地加成 ----
            MovePlayerAway(2f);
            yield return new WaitForSeconds(0.25f);
            Assert.AreEqual(0, shooter.HighGroundTier, "站在地面时没有高地档位");
            SetPrivateField(shooter, "_aimDir", Vector2.right);
            fire.Invoke(shooter, new object[] { musket, new Vector2(12f, 0.6f) });
            yield return null;
            Projectile[] shots = Object.FindObjectsOfType<Projectile>();
            Assert.AreEqual(1, shots.Length, "开火后应生成 1 发子弹");
            Assert.AreEqual(musket.damage, shots[0].Damage, 0.01f, "地面平射伤害不加成");
            Object.Destroy(shots[0].gameObject);
            yield return null;

            // ---- 薄平台俯射：+15% ----
            p.transform.position = new Vector3(12f, 2.4f + PlayerController.Height * 0.5f + 0.03f, 0f);
            prb.SetVelocity(Vector2.zero);
            yield return new WaitForSeconds(0.3f);
            Assert.IsTrue(p.IsGrounded && p.OnThinPlatform, "玩家应站在薄平台上");
            Assert.AreEqual(1, shooter.HighGroundTier, "薄平台 = 高地档位 1");
            SetPrivateField(shooter, "_aimDir", new Vector2(0.6f, -0.8f));
            fire.Invoke(shooter, new object[] { musket, new Vector2(14f, 0.5f) });
            yield return null;
            shots = Object.FindObjectsOfType<Projectile>();
            Assert.AreEqual(1, shots.Length);
            Assert.AreEqual(musket.damage * 1.15f, shots[0].Damage, 0.02f, "薄平台俯射 +15% 伤害");
            Object.Destroy(shots[0].gameObject);
            yield return null;

            // ---- 可破坏高台俯射：+25% ----
            p.transform.position = new Vector3(18.5f, 4.4f + PlayerController.Height * 0.5f + 0.03f, 0f);
            prb.SetVelocity(Vector2.zero);
            yield return new WaitForSeconds(0.3f);
            Assert.IsTrue(p.OnBreakablePlatform, "玩家应站在可破坏高台上");
            Assert.AreEqual(2, shooter.HighGroundTier, "可破坏高台 = 高地档位 2");
            SetPrivateField(shooter, "_aimDir", new Vector2(0.6f, -0.8f));
            fire.Invoke(shooter, new object[] { musket, new Vector2(20f, 0.5f) });
            yield return null;
            shots = Object.FindObjectsOfType<Projectile>();
            Assert.AreEqual(1, shots.Length);
            Assert.AreEqual(musket.damage * 1.25f, shots[0].Damage, 0.02f, "可破坏高台俯射 +25% 伤害");
            Object.Destroy(shots[0].gameObject);
            yield return null;

            // ---- 装填 −15%：站在可破坏高台上装填时间 ×0.85 ----
            WeaponRuntime w = shooter.CurrentGun;
            w.Refill();
            Assert.IsTrue(w.TryFire(), "打 1 发");
            w.ForceReload();
            float expectHigh = musket.reloadTime * (1f / w.MaxAmmo) * 0.85f;
            Assert.AreEqual(expectHigh, w.ReloadTotal, 0.003f, "可破坏高台：装填时间 −15%");
            // 回到地面：装填倍率恢复 1.0
            MovePlayerAway(2f);
            yield return new WaitForSeconds(0.25f);
            w.Refill();
            Assert.IsTrue(w.TryFire(), "打 1 发");
            w.ForceReload();
            float expectGround = musket.reloadTime * (1f / w.MaxAmmo);
            Assert.AreEqual(expectGround, w.ReloadTotal, 0.003f, "地面装填不加成");
        }

        // ==================================================================
        // 103. v4.9 掩体：矮墙 / 可破坏高台挡敌方子弹；矮墙只挡敌方子弹，玩家子弹穿过
        // ==================================================================
        [UnityTest]
        public IEnumerator Terrain_SolidCover_BlocksEnemyBullets_LowWallPassesPlayerBullets()
        {
            yield return Boot();
            _gm.StartLevel(LevelDatabase.IndexOf(0, 1));   // 1-2（推进关：带矮墙 / 高台 / 吊石）
            yield return null;
            _gm.Level.CancelPendingSpawns();
            Enemy.DestroyAll();
            yield return null;
            LevelDef def = _gm.Level.Def;

            PlatformSpec wall = null, high = null;
            foreach (PlatformSpec pl in def.platforms)
            {
                if (pl.lowWall) wall = pl;
                if (pl.breakable && high == null) high = pl;
            }
            Assert.IsNotNull(wall, "推进关应有矮墙掩体");
            Assert.IsNotNull(high, "推进关应有可破坏高台");
            float wx = wall.x, topY = wall.height;

            PlayerController p = PlayerController.Instance;
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();
            p.transform.position = new Vector3(wx - 2.6f, PlayerController.Height * 0.5f + 0.03f, 0f);
            prb.SetVelocity(Vector2.zero);
            yield return new WaitForSeconds(0.25f);
            p.Health.Init(100f);

            // 1) 敌方子弹从矮墙右侧水平射来（高度在墙体内）→ 被挡下，玩家不掉血
            Projectile.LaunchEnemy(new Vector2(wx + 2.2f, 0.8f), Vector2.left, 12f, 10f);
            yield return new WaitForSeconds(0.5f);
            Assert.AreEqual(100f, p.Health.currentHp, 0.01f, "矮墙应挡下敌方子弹");
            Assert.AreEqual(0, Object.FindObjectsOfType<Projectile>().Length, "被挡下的敌方子弹应销毁");

            // 2) 高于矮墙顶面的敌方子弹不被挡（继续飞行）
            Projectile.LaunchEnemy(new Vector2(wx + 2.2f, topY + 1.4f), Vector2.left, 12f, 10f);
            yield return new WaitForSeconds(0.15f);
            Assert.AreEqual(1, Object.FindObjectsOfType<Projectile>().Length, "高于矮墙顶面的子弹不被挡");
            foreach (Projectile pj in Object.FindObjectsOfType<Projectile>()) Object.Destroy(pj.gameObject);
            yield return null;

            // 3) 玩家子弹从矮墙左侧水平射向墙 → 穿过矮墙命中墙后敌人（v4.9：矮墙只挡敌方子弹）
            Enemy behind = Enemy.Spawn(EnemyKind.Shooter, new Vector2(wx + 2.6f, 0f));
            behind.Health.Init(100f);
            Rigidbody2D brb = behind.GetComponent<Rigidbody2D>();
            brb.bodyType = RigidbodyType2D.Kinematic;
            brb.SetVelocity(Vector2.zero);
            behind.transform.position = new Vector3(wx + 2.6f, 0.6f, 0f);
            yield return null;
            WeaponDef musket = WeaponDatabase.Guns[1];
            Projectile.Launch(musket, new Vector2(wx - 2.0f, 0.8f), Vector2.right, false);
            yield return new WaitForSeconds(0.5f);
            Assert.Less(behind.Health.currentHp, 99f, "矮墙不挡玩家子弹，墙后敌人应被命中（v4.9）");
            Assert.AreEqual(100f - musket.damage, behind.Health.currentHp, 0.5f, "玩家子弹穿过矮墙造成完整伤害");
            LowWall coverWall = null;
            foreach (LowWall lw in LowWall.All) if (Mathf.Abs(lw.transform.position.x - wx) < 0.05f) coverWall = lw;
            Assert.IsNotNull(coverWall, "玩家子弹不应损坏或移除矮墙");
            Assert.AreEqual(LowWall.DefaultHits, coverWall.hitsLeft, "矮墙耐久只受近战攻击影响");

            // 4) 可破坏高台同样挡敌方子弹（从高台上方向下射来的子弹被挡下）
            float hx = high.x, hTop = high.y + high.height * 0.5f;
            Projectile.LaunchEnemy(new Vector2(hx, hTop + 2.2f), Vector2.down, 12f, 10f);
            yield return new WaitForSeconds(0.3f);
            Assert.AreEqual(0, Object.FindObjectsOfType<Projectile>().Length, "可破坏高台应挡下敌方子弹");
        }

        // ==================================================================
        // 104. v4.9 矮墙：可被近战怪拆掉（走到墙前蓄力攻击，2 次命中后拆除并继续追击）；
        //      玩家可以站上矮墙顶面（高地档位 1）
        // ==================================================================
        [UnityTest]
        public IEnumerator Terrain_LowWall_EnemyBreaksIt_And_PlayerStandsOnTop()
        {
            yield return Boot();
            _gm.StartLevel(LevelDatabase.IndexOf(0, 1));
            yield return null;
            _gm.Level.CancelPendingSpawns();
            Enemy.DestroyAll();
            yield return null;
            LevelDef def = _gm.Level.Def;
            PlatformSpec wallSpec = null;
            foreach (PlatformSpec pl in def.platforms) if (pl.lowWall) { wallSpec = pl; break; }
            Assert.IsNotNull(wallSpec, "推进关应有矮墙掩体");
            float wx = wallSpec.x, topY = wallSpec.height;

            PlayerController p = PlayerController.Instance;
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();

            // ---- 玩家站上矮墙顶面 ----
            p.transform.position = new Vector3(wx, topY + PlayerController.Height * 0.5f + 0.03f, 0f);
            prb.SetVelocity(Vector2.zero);
            yield return new WaitForSeconds(0.3f);
            Assert.IsTrue(p.IsGrounded && p.OnLowWall, "玩家应能站上矮墙顶面");
            Assert.AreEqual(1, p.HighGroundTier, "矮墙顶面 = 高地档位 1");
            Assert.IsTrue(p.OnElevatedPlatform, "矮墙顶面属于高地平台");

            // ---- 近战怪走到墙前拆墙：2 次近战命中后拆除，然后越过矮墙继续追击 ----
            p.Health.Init(100f);
            p.transform.position = new Vector3(wx + 2.8f, PlayerController.Height * 0.5f + 0.03f, 0f);
            prb.SetVelocity(Vector2.zero);
            yield return new WaitForSeconds(0.25f);

            LowWall wall = null;
            foreach (LowWall w in LowWall.All) if (Mathf.Abs(w.transform.position.x - wx) < 0.05f) wall = w;
            Assert.IsNotNull(wall, "关卡应生成矮墙组件");
            Assert.AreEqual(LowWall.DefaultHits, wall.hitsLeft, "矮墙初始耐久 2 次近战命中");

            Enemy rusher = Enemy.Spawn(EnemyKind.Rusher, new Vector2(wx - 2.6f, 0f));
            yield return null;
            float t0 = Time.time;
            bool windupSeen = false, firstHitSeen = false, crossed = false, stoppedAtWall = false;
            while (Time.time - t0 < 8f)
            {
                p.Health.Heal(100f);
                if (rusher != null && rusher.IsAlive)
                {
                    if (rusher.IsMeleeWindingUp) windupSeen = true;
                    if (wall != null && wall.hitsLeft < LowWall.DefaultHits) firstHitSeen = true;
                    if (rusher.transform.position.x < wx - 1.0f && Mathf.Abs(rusher.GetComponent<Rigidbody2D>().GetVelocity().x) < 0.1f)
                        stoppedAtWall = true;
                    if (wall == null || wall.Broken || wall.hitsLeft <= 0)
                    {
                        if (rusher.transform.position.x > wx + 1.2f && rusher.transform.position.y < 1.5f)
                        {
                            crossed = true;
                            break;
                        }
                    }
                }
                yield return null;
            }
            Assert.IsTrue(stoppedAtWall, "近战怪应停在矮墙前（不会直接跳过 / 卡在墙前原地踏步）");
            Assert.IsTrue(windupSeen, "近战怪拆墙前应先进入近战前摇（可读 / 可打断）");
            Assert.IsTrue(firstHitSeen, "近战前摇结束后应打掉矮墙 1 点耐久");
            Assert.IsTrue(crossed, "矮墙被拆掉后近战怪应越过原墙位置继续追击");
            Assert.IsTrue(wall == null || wall.Broken, "矮墙应在第 2 次近战命中后被拆除");
            int remainingWalls = 0;
            foreach (LowWall lw in LowWall.All) if (lw != null) remainingWalls++;
            Assert.AreEqual(0, remainingWalls, "v5.0：1-2 仅 1 面矮墙（每种地形 1 个），拆掉后场景里应剩 0 面");
        }

        // ==================================================================
        // 105. v4.8 可击落吊石：被玩家子弹击中后坠落，砸击下方敌人（伤害 + 眩晕），一次性
        // ==================================================================
        [UnityTest]
        public IEnumerator Terrain_DropRock_TriggeredByShot_FallsAndDamagesEnemies()
        {
            yield return Boot();
            _gm.StartLevel(LevelDatabase.IndexOf(0, 1));
            yield return null;
            _gm.Level.CancelPendingSpawns();
            Enemy.DestroyAll();
            yield return null;
            LevelDef def = _gm.Level.Def;
            Assert.GreaterOrEqual(def.dropRocks.Count, 1, "推进关应生成可击落吊石");
            DropRockSpec spec = def.dropRocks[0];
            DropRock rock = null;
            foreach (DropRock r in DropRock.All) if (Mathf.Abs(r.Position.x - spec.x) < 0.01f) rock = r;
            Assert.IsNotNull(rock, "关卡应生成吊石对象");
            Assert.IsFalse(rock.Dropped, "吊石初始悬挂未坠落");

            Enemy target = Enemy.Spawn(EnemyKind.Shooter, new Vector2(spec.x, 0f));
            target.Health.Init(200f);
            Rigidbody2D trb = target.GetComponent<Rigidbody2D>();
            trb.bodyType = RigidbodyType2D.Kinematic;
            trb.SetVelocity(Vector2.zero);
            target.transform.position = new Vector3(spec.x, 0.6f, 0f);
            yield return null;

            // 玩家子弹击中吊石 → 触发坠落
            WeaponDef musket = WeaponDatabase.Guns[1];
            Projectile.Launch(musket, new Vector2(spec.x - 2.5f, spec.topY), Vector2.right, false);
            float t0 = Time.time;
            while (rock != null && !rock.Dropped && Time.time - t0 < 1f) yield return null;
            Assert.IsTrue(rock == null || rock.Dropped, "子弹击中吊石应触发坠落");

            // 等落地砸击
            t0 = Time.time;
            while (rock != null && !rock.Resolved && Time.time - t0 < 2f) yield return null;
            yield return null;
            Assert.IsTrue(rock == null || rock.Resolved, "吊石落地砸击后应结算并销毁（一次性）");
            Assert.IsFalse(DropRock.All.Contains(rock), "已砸击的吊石应从场景列表移除");
            float dealt = 200f - target.Health.currentHp;
            Assert.AreEqual(DropRock.RockDamage * 2f, dealt, 0.5f, "坠落撞到 + 落地砸击各 40 伤害（共 80）");
        }

        // ==================================================================
        // 106. v5.0 章节环境主题与地形：每章 6 种主题地形在每关各 1 个（无重复小地形单位），
        //      三个战区地形组合两两不同；主题名 / 配色 / 1-1 教学 / 防守 / 首领 / 挑战场地规则
        // ==================================================================
        [Test]
        public void Terrain_ChapterTheme_NoDuplicateUnits_AndThemeRestriction()
        {
            // 三章背景环境主题（中世纪法术题材，无现代元素）互不相同
            string[] expectNames = { "暮霭枯林", "熔炉地窟", "裂界王庭" };
            for (int ch = 0; ch < LevelDatabase.ChapterCount; ch++)
            {
                ChapterEnv env = LevelDatabase.ChapterEnvs[ch];
                Assert.AreEqual(expectNames[ch], env.name, "第 " + (ch + 1) + " 章环境主题名");
                Assert.AreEqual(6, env.terrainNames.Length, "每章 6 种主题地形称呼（薄平台 / 高台 / 矮墙 / 吊石 / 危险区 / 上升气流）");
                foreach (string tn in env.terrainNames) Assert.IsFalse(string.IsNullOrEmpty(tn), "主题地形称呼不能为空");
                Assert.AreNotEqual(LevelDatabase.ChapterEnvs[(ch + 1) % 3].name, env.name, "三章环境名互不相同");
            }
            // 同一种地形在不同章节称呼 / 配色不同（不同背景不同表现形式）
            Assert.AreNotEqual(LevelDatabase.ChapterEnvs[0].TerrainName(TerrainKind.Hazard), LevelDatabase.ChapterEnvs[1].TerrainName(TerrainKind.Hazard), "危险区：荆棘丛 / 熔岩池");
            Assert.AreNotEqual(LevelDatabase.ChapterEnvs[1].TerrainName(TerrainKind.Updraft), LevelDatabase.ChapterEnvs[2].TerrainName(TerrainKind.Updraft), "上升气流：地热热风井 / 虚空升流");
            Assert.AreNotEqual(LevelDatabase.ChapterEnvs[0].thinColor, LevelDatabase.ChapterEnvs[2].thinColor, "同种地形在不同章节配色不同");

            for (int ch = 0; ch < LevelDatabase.ChapterCount; ch++)
            {
                for (int st = 0; st < LevelDatabase.StagesPerChapter; st++)
                {
                    LevelDef def = LevelDatabase.Levels[LevelDatabase.IndexOf(ch, st)];
                    Assert.AreEqual(ch, def.envIndex, def.Code + " 环境主题下标");

                    if (st == 3)
                    {
                        // 防守关：6 种主题地形各 1 个（不再重复薄平台）
                        AssertThemeKit(def, 1);
                        continue;
                    }
                    if (st == 6)
                    {
                        // 首领关：不放开可破坏高台 / 矮墙 / 危险区（避免被打碎、挡首领走位或额外掉血）；薄平台 + 吊石 + 上升气流各 1
                        foreach (PlatformSpec pl in def.platforms)
                        {
                            Assert.IsFalse(pl.breakable, def.Code + " 首领关平台不可破坏");
                            Assert.IsFalse(pl.lowWall, def.Code + " 首领关不放矮墙");
                        }
                        Assert.AreEqual(0, def.hazards.Count, def.Code + " 首领关不放危险区");
                        Assert.AreEqual(1, CountThin(def), def.Code + " 首领关 1 块薄平台（不重复）");
                        Assert.AreEqual(0, CountHigh(def), def.Code + " 首领关 0 块可破坏高台");
                        Assert.AreEqual(1, def.dropRocks.Count, def.Code + " 首领关 1 个吊石");
                        Assert.AreEqual(1, def.updrafts.Count, def.Code + " 首领关 1 个上升气流");
                        continue;
                    }

                    // 推进关（含 1-1）：6 种主题地形各恰好 1 个——整关没有任何重复的小地形单位
                    AssertThemeKit(def, 1);
                    Assert.AreEqual(3, def.zones.Count, def.Code + " 3 个遭遇战区");

                    // 三个战区各分到 2 种不同地形，且组合两两不同（每个部分地形不重复）
                    List<string> sigs = new List<string>();
                    for (int z = 0; z < def.zones.Count; z++)
                    {
                        ZoneSpec zone = def.zones[z];
                        List<TerrainKind> kinds = new List<TerrainKind>();
                        foreach (PlatformSpec pl in def.platforms)
                        {
                            if (pl.x < zone.triggerX || pl.x > zone.lockX) continue;
                            if (pl.breakable) kinds.Add(TerrainKind.High);
                            else if (pl.lowWall) kinds.Add(TerrainKind.Wall);
                            else if (pl.oneWay) kinds.Add(TerrainKind.Thin);
                        }
                        foreach (DropRockSpec r in def.dropRocks) if (r.x >= zone.triggerX && r.x <= zone.lockX) kinds.Add(TerrainKind.Rock);
                        foreach (HazardSpec h in def.hazards) if (h.x >= zone.triggerX && h.x <= zone.lockX) kinds.Add(TerrainKind.Hazard);
                        foreach (UpdraftSpec u in def.updrafts) if (u.x >= zone.triggerX && u.x <= zone.lockX) kinds.Add(TerrainKind.Updraft);
                        Assert.AreEqual(2, kinds.Count, def.Code + " 第 " + (z + 1) + " 战区应有 2 种主题地形（实际 " + kinds.Count + "）");
                        Assert.AreEqual(2, new HashSet<TerrainKind>(kinds).Count, def.Code + " 战区内地形种类不重复");
                        kinds.Sort();
                        sigs.Add(string.Join(",", kinds));
                    }
                    Assert.AreEqual(3, new HashSet<string>(sigs).Count, def.Code + " 三个战区的地形组合应两两不同");
                }
            }

            // 1-1：开场教学提示 + 本章专属危险区 / 上升气流（各 1 个），保留核心教学缺口 22–25.5 / 46–49.5
            LevelDef l1 = LevelDatabase.Levels[0];
            Assert.IsFalse(string.IsNullOrEmpty(l1.introHint), "1-1 应有开场教学提示");
            Assert.AreEqual(1, l1.hazards.Count, "1-1 有 1 处荆棘丛（危险区）");
            Assert.AreEqual(1, l1.updrafts.Count, "1-1 有 1 股林间风涡（上升气流）");
            bool hasGroundA = false, hasGroundB = false;
            foreach (PlatformSpec pl in l1.platforms)
            {
                if (pl.oneWay || pl.breakable || pl.lowWall) continue;
                float left = pl.x - pl.width * 0.5f, right = pl.x + pl.width * 0.5f;
                if (Mathf.Abs(left + LevelDatabase.EdgePad) < 0.01f && Mathf.Abs(right - 22f) < 0.01f) hasGroundA = true;
                if (Mathf.Abs(left - 25.5f) < 0.01f && Mathf.Abs(right - 46f) < 0.01f) hasGroundB = true;
            }
            Assert.IsTrue(hasGroundA && hasGroundB, "1-1 地面分段保持教学缺口 [22,25.5] / [25.5,46]");

            // 挑战竞技场：无章节主题，每种地形最多 1 个，不放章节专属的危险区 / 上升气流
            LevelDef arena = LevelDatabase.CreateChallengeArena("测试竞技场", 60f, 14);
            Assert.AreEqual(-1, arena.envIndex, "挑战模式无章节环境主题");
            Assert.AreEqual(0, arena.hazards.Count + arena.updrafts.Count, "挑战竞技场不放章节专属地形");
            Assert.AreEqual(1, CountThin(arena), "挑战竞技场薄平台不重复");
            Assert.AreEqual(1, arena.dropRocks.Count, "挑战竞技场 1 个吊石");
            Assert.AreEqual(1, CountHigh(arena), "挑战竞技场 1 块可破坏高台");
            int arenaLow = 0;
            foreach (PlatformSpec pl in arena.platforms) if (pl.lowWall) arenaLow++;
            Assert.AreEqual(1, arenaLow, "挑战竞技场 1 面矮墙");
        }

        private static int CountThin(LevelDef def)
        {
            int n = 0;
            foreach (PlatformSpec pl in def.platforms) if (pl.oneWay && !pl.breakable) n++;
            return n;
        }

        private static int CountHigh(LevelDef def)
        {
            int n = 0;
            foreach (PlatformSpec pl in def.platforms) if (pl.breakable) n++;
            return n;
        }

        private static void AssertThemeKit(LevelDef def, int expectEach)
        {
            int thin = 0, high = 0, wall = 0;
            foreach (PlatformSpec pl in def.platforms)
            {
                if (pl.breakable) high++;
                else if (pl.lowWall) wall++;
                else if (pl.oneWay) thin++;
            }
            Assert.AreEqual(expectEach, thin, def.Code + " 薄平台数量（不重复）");
            Assert.AreEqual(expectEach, high, def.Code + " 可破坏高台数量（不重复）");
            Assert.AreEqual(expectEach, wall, def.Code + " 矮墙数量（不重复）");
            Assert.AreEqual(expectEach, def.dropRocks.Count, def.Code + " 吊石数量（不重复）");
            Assert.AreEqual(expectEach, def.hazards.Count, def.Code + " 地面危险区数量（不重复）");
            Assert.AreEqual(expectEach, def.updrafts.Count, def.Code + " 上升气流数量（不重复）");
        }

        // ==================================================================
        // 107. v4.9 修复：玩家贴着矮墙一直按 D 起跳不再卡墙（玩家与平台统一零摩擦材质）
        // ==================================================================
        [UnityTest]
        public IEnumerator Terrain_LowWall_PlayerJumpsOver_WhileHoldingRight()
        {
            yield return Boot();
            _gm.StartLevel(LevelDatabase.IndexOf(0, 1));
            yield return null;
            _gm.Level.CancelPendingSpawns();
            Enemy.DestroyAll();
            yield return null;
            LevelDef def = _gm.Level.Def;
            PlatformSpec wallSpec = null;
            foreach (PlatformSpec pl in def.platforms) if (pl.lowWall) { wallSpec = pl; break; }
            Assert.IsNotNull(wallSpec, "推进关应有矮墙掩体");
            float wx = wallSpec.x, halfW = wallSpec.width * 0.5f;

            PlayerController p = PlayerController.Instance;
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();
            Assert.IsTrue(prb.sharedMaterial != null && Mathf.Abs(prb.sharedMaterial.friction) < 0.0001f,
                "玩家刚体应使用零摩擦材质，避免贴墙起跳被墙面摩擦削掉上升速度");

            // 贴墙左侧站好
            p.Health.Init(100f);
            p.transform.position = new Vector3(wx - halfW - PlayerController.Width * 0.5f - 0.02f, PlayerController.Height * 0.5f + 0.02f, 0f);
            prb.SetVelocity(Vector2.zero);
            yield return new WaitForSeconds(0.25f);
            Assert.IsTrue(p.IsGrounded, "玩家应站在矮墙左侧地面");

            // 关闭控制器 Update，用固定速度模拟「一直按住 D」：先顶着墙 0.15 秒，再按跳跃并持续向右推
            p.enabled = false;
            float t0 = Time.time;
            bool jumped = false;
            bool cleared = false;
            while (Time.time - t0 < 2.5f)
            {
                float vy = prb.GetVelocity().y;
                if (!jumped && Time.time - t0 > 0.15f)
                {
                    vy = p.jumpSpeed;
                    jumped = true;
                }
                prb.SetVelocity(new Vector2(p.moveSpeed, vy));
                Vector3 pos = p.transform.position;
                if (jumped && pos.x > wx + halfW + 0.35f && pos.y < 1.2f)
                {
                    cleared = true;
                    break;
                }
                yield return new WaitForFixedUpdate();
            }
            yield return null;
            Vector3 finalPos = p.transform.position;
            p.enabled = true;
            yield return null;
            Assert.IsTrue(cleared, "贴着矮墙按住 D 起跳应越过矮墙继续向右（不应卡在墙边），实际 x=" + finalPos.x.ToString("0.00")
                + "，墙左缘 " + (wx - halfW).ToString("0.00") + "，y=" + finalPos.y.ToString("0.00"));
            Assert.Greater(finalPos.x, wx + halfW + 0.2f, "玩家应到达矮墙右侧");
            Assert.Greater(finalPos.y, 0.2f, "玩家越过矮墙后应站在地面 / 平台上，没有掉出地图");
        }

        // ==================================================================
        // 108. v5.0 上升气流：进入气流柱被持续托起，到顶后不再托起；离开后正常下落
        // ==================================================================
        [UnityTest]
        public IEnumerator Terrain_Updraft_LiftsPlayer_ToTop_ThenStops()
        {
            yield return Boot();
            _gm.StartLevel(0);
            yield return null;
            _gm.Level.CancelPendingSpawns();
            Enemy.DestroyAll();
            yield return null;
            LevelDef def = _gm.Level.Def;
            Assert.AreEqual(1, def.updrafts.Count, "1-1 应有 1 股上升气流");
            UpdraftSpec spec = def.updrafts[0];
            Assert.AreEqual(1, Updraft.All.Count, "场景应生成 1 个上升气流区域");
            Assert.IsNotNull(Updraft.All[0]);
            PlayerController p = PlayerController.Instance;
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();
            p.Health.Init(100f);
            p.transform.position = new Vector3(spec.x, PlayerController.Height * 0.5f + 0.03f, 0f);
            prb.SetVelocity(Vector2.zero);
            yield return new WaitForSeconds(0.2f);

            float top = spec.height;
            float maxFeet = 0f;
            float t0 = Time.time;
            while (Time.time - t0 < 1.4f)
            {
                p.Health.Heal(100f);
                maxFeet = Mathf.Max(maxFeet, p.transform.position.y - PlayerController.Height * 0.5f);
                yield return null;
            }
            Assert.Greater(maxFeet, 3.2f, "站在气流柱内应被持续托起（实际最高脚底 y=" + maxFeet.ToString("0.00") + "）");
            Assert.LessOrEqual(maxFeet, top + 1.4f, "到达气流柱顶面后不再继续上升（应悬停在柱顶附近而不是无限飞高）");

            // 离开气流：正常落回地面
            p.transform.position = new Vector3(spec.x - 8f, PlayerController.Height * 0.5f + 0.03f, 0f);
            prb.SetVelocity(Vector2.zero);
            yield return new WaitForSeconds(0.15f);
            Assert.Less(p.transform.position.y, 1.2f, "离开气流后不会被继续托起，正常落地");
        }

        // ==================================================================
        // 109. v5.0 地面危险区：玩家站在里面持续掉血、离开后停止；敌人（被冰冻留在危险区）持续掉血可地形杀
        // ==================================================================
        [UnityTest]
        public IEnumerator Terrain_HazardZone_DamagesPlayerAndKillsEnemy()
        {
            yield return Boot();
            _gm.StartLevel(0);
            yield return null;
            _gm.Level.CancelPendingSpawns();
            Enemy.DestroyAll();
            yield return null;
            LevelDef def = _gm.Level.Def;
            Assert.AreEqual(1, def.hazards.Count, "1-1 应有 1 处荆棘丛（危险区）");
            HazardSpec spec = def.hazards[0];
            Assert.AreEqual(1, HazardZone.All.Count, "场景应生成 1 个危险区");
            Assert.AreEqual(2.0f, HazardZone.FirstTickDelay, 0.0001f, "v5.7：进入危险区后首次出伤延迟 2 秒");
            Assert.AreEqual(0.8f, HazardZone.TickInterval, 0.0001f, "v5.7：首次出伤后每次出伤间隔 0.8 秒");
            PlayerController p = PlayerController.Instance;
            Rigidbody2D prb = p.GetComponent<Rigidbody2D>();
            p.Health.Init(100f);
            p.transform.position = new Vector3(spec.x, PlayerController.Height * 0.5f + 0.03f, 0f);
            prb.SetVelocity(Vector2.zero);
            float enterTime = Time.time;

            // 首次出伤：进入后 2 秒才出第一下（1.5 秒内不应掉血）
            yield return new WaitForSeconds(1.5f);
            Assert.AreEqual(100f, p.Health.currentHp, 0.01f, "进入危险区后 1.5 秒内不应出伤（首次出伤 2 秒）");
            float hit1Time = -1f, hit2Time = -1f;
            float tLoop = Time.time;
            while (Time.time - tLoop < 1.2f && p.Health.currentHp >= 99.99f) yield return null;
            hit1Time = Time.time;
            Assert.Less(p.Health.currentHp, 99.99f, "进入 2 秒后应首次出伤");
            Assert.AreEqual(100f - HazardZone.PlayerDamage, p.Health.currentHp, 0.05f, "首次出伤 12 点（100 → 88）");
            Assert.Greater(hit1Time - enterTime, 1.9f, "首次出伤时刻应在进入后约 2 秒（实际 " + (hit1Time - enterTime).ToString("0.00") + " 秒）");
            Assert.Less(hit1Time - enterTime, 2.3f, "首次出伤时刻不应晚于 2.3 秒");

            // 第二次出伤：首次后 0.8 秒（0.4 秒内不应出伤；0.8 秒后掉到 76）
            yield return new WaitForSeconds(0.4f);
            Assert.AreEqual(100f - HazardZone.PlayerDamage, p.Health.currentHp, 0.05f, "首次出伤后 0.4 秒内不应再次出伤（间隔 0.8 秒）");
            float hp1 = p.Health.currentHp;
            tLoop = Time.time;
            while (Time.time - tLoop < 1.0f && p.Health.currentHp >= hp1 - 0.01f) yield return null;
            hit2Time = Time.time;
            Assert.AreEqual(100f - HazardZone.PlayerDamage * 2f, p.Health.currentHp, 0.05f, "第二次出伤再扣 12（88 → 76）");
            float interval = hit2Time - hit1Time;
            Assert.Greater(interval, 0.72f, "两次出伤间隔应约 0.8 秒（实际 " + interval.ToString("0.00") + " 秒）");
            Assert.Less(interval, 1.0f, "两次出伤间隔不应超过 1.0 秒（实际 " + interval.ToString("0.00") + " 秒）");

            // 离开危险区（到左侧安全地面 x=42，避开 46–49.5 缺口）后不再掉血；再次进入重新按 2 秒计算首次出伤
            p.transform.position = new Vector3(spec.x - 12f, PlayerController.Height * 0.5f + 0.03f, 0f);
            prb.SetVelocity(Vector2.zero);
            yield return new WaitForSeconds(1.4f);
            float hpLeft = p.Health.currentHp;
            yield return new WaitForSeconds(0.9f);
            Assert.AreEqual(hpLeft, p.Health.currentHp, 0.05f, "离开危险区后不再掉血（也不会带入上次计时）");

            // 敌人站在危险区里：同样进入后 2 秒首次出伤、之后每 0.8 秒出伤 → 被地形杀（冰冻定住避免它走出危险区）
            Enemy victim = Enemy.Spawn(EnemyKind.Rusher, new Vector2(spec.x, 0f));
            yield return null;
            victim.ApplyFreeze(8f);
            float hp0 = victim.Health.currentHp;
            yield return new WaitForSeconds(1.4f);
            Assert.IsTrue(victim != null && victim.IsAlive && Mathf.Abs(victim.Health.currentHp - hp0) < 0.05f,
                "敌人进入危险区 1.4 秒内不应出伤（首次出伤同样 2 秒）");
            float tV = Time.time;
            while (victim != null && victim.IsAlive && Mathf.Abs(victim.Health.currentHp - hp0) < 0.05f && Time.time - tV < 1.5f) yield return null;
            Assert.IsTrue(victim != null && victim.Health.currentHp < hp0 - 5f, "敌人进入约 2 秒后应首次出伤（扣 16）");
            float deadline = Time.time + 6f;
            while (victim != null && victim.IsAlive && Time.time < deadline) yield return null;
            Assert.IsTrue(victim == null || !victim.IsAlive, "敌人留在危险区里应被慢慢烧死（首次 2 秒 + 每 0.8 秒 16 点，可作地形杀）");
        }

        // ==================================================================
        // 110. v5.0 出怪：整波错开出场（不再同一帧全出）、入场方式分散（右侧地面 / 平台顶 / 破土钻出），
        //      战场内部也会出现敌人，不再全部从右侧地面挤进来
        // ==================================================================
        [UnityTest]
        public IEnumerator Spawns_Staggered_And_VariedEntries_NotAllClumpedAtRightEdge()
        {
            yield return Boot();
            _gm.StartLevel(0);
            yield return null;
            PlayerController p = PlayerController.Instance;
            ZoneSpec zone = LevelDatabase.Levels[0].zones[0];
            MovePlayerAway(zone.triggerX + 0.2f);
            yield return null;
            Assert.IsTrue(_gm.Level.EncounterActive, "应进入第一个战区");
            int burst = _gm.Level.LastBurstSize;
            Assert.GreaterOrEqual(burst, LevelManager.PeakBurstMin, "进场第一波 4 只以上");
            Assert.LessOrEqual(Enemy.All.Count, 1, "整波不再同一帧全部刷出");
            Assert.AreEqual(burst, Enemy.All.Count + _gm.Level.PendingSpawnQueueCount, "整波 = 已出场 + 队列");

            HashSet<Enemy> seen = new HashSet<Enemy>();
            HashSet<SpawnEntry> entries = new HashSet<SpawnEntry>();
            List<Vector2> spawnPoints = new List<Vector2>();
            float deadline = Time.time + 4f;
            while (seen.Count < burst && Time.time < deadline)
            {
                p.Health.Heal(100f);
                for (int i = 0; i < Enemy.All.Count; i++)
                {
                    Enemy e = Enemy.All[i];
                    if (e == null || !seen.Add(e)) continue;
                    entries.Add(e.Entry);
                    spawnPoints.Add(e.transform.position);
                }
                yield return null;
            }
            Assert.AreEqual(burst, seen.Count, "第一波所有敌人最终都应出场");
            Assert.IsTrue(entries.Contains(SpawnEntry.Edge), "应有从右侧地面走入的敌人");
            Assert.IsTrue(entries.Count >= 2, "应至少有 2 种入场方式（右侧地面 / 平台顶 / 破土钻出），实际 " + entries.Count + " 种");
            bool hasInterior = false;
            for (int i = 0; i < spawnPoints.Count; i++)
                if (spawnPoints[i].x < _gm.Level.EncounterLockX - 3f) { hasInterior = true; break; }
            Assert.IsTrue(hasInterior, "应有敌人在战区内部（平台顶 / 破土点）出现，而不是全部从右侧挤进来");
        }

        // ==================================================================
        // 111. v5.1 天赋「符石槽位」：每级 4 天赋点、+1 槽（3 → 6），满级 3 级；
        //      不再靠通关首领关开槽；准备界面按新槽位放行；升级立即写档
        // ==================================================================
        [UnityTest]
        public IEnumerator RuneSlotTalent_Costs4PerLevel_UnlocksUpToSixSlots()
        {
            yield return Boot();
            MetaProgress meta = _gm.Meta;
            Assert.AreEqual(0, meta.talentRuneSlot, "开局符石槽位天赋 0 级");
            Assert.AreEqual(3, meta.UnlockedSlotCount, "开局 3 个符石槽");
            Assert.AreEqual(4, meta.TalentNextCost(TalentId.RuneSlot), "符石槽位下一级需 4 天赋点");
            Assert.AreEqual(3, meta.TalentMaxLevel(TalentId.RuneSlot), "符石槽位满级 3 级");
            Assert.AreEqual("符石槽位", MetaProgress.TalentName(TalentId.RuneSlot));

            // 通关三章首领关不再直接开槽
            meta.MarkCleared(LevelDatabase.IndexOf(0, LevelDatabase.StagesPerChapter - 1));
            meta.MarkCleared(LevelDatabase.IndexOf(1, LevelDatabase.StagesPerChapter - 1));
            meta.MarkCleared(LevelDatabase.IndexOf(2, LevelDatabase.StagesPerChapter - 1));
            Assert.AreEqual(3, meta.UnlockedSlotCount, "通关首领关不再直接开符石槽（只能靠天赋）");

            // 3 点不够；4 点升 1 级 → 4 槽，扣点并立即写档
            meta.talentPoints = 3;
            Assert.IsFalse(_gm.UpgradeTalent(TalentId.RuneSlot), "3 天赋点不足以升级符石槽位（需 4 点）");
            Assert.AreEqual(3, meta.UnlockedSlotCount);
            meta.talentPoints = 4;
            Assert.IsTrue(_gm.UpgradeTalent(TalentId.RuneSlot), "4 天赋点升级符石槽位 1 级");
            Assert.AreEqual(0, meta.talentPoints, "升级扣 4 点");
            Assert.AreEqual(4, meta.UnlockedSlotCount, "1 级 → 4 槽");
            Assert.AreEqual(1, SaveSystem.Load().talentRuneSlot, "升级结果立即写入存档");

            // 准备界面：4 槽可镶嵌第 4 颗，第 5 颗仍拒绝
            for (int i = 0; i < 6; i++) meta.AddStone(new RuneStone("zhuohen", (int)RuneRarity.Purple));
            _gm.RequestLevel(0);
            yield return null;
            Assert.AreEqual(GameState.Prepare, _gm.State);
            Assert.IsTrue(_gm.TogglePrepStone(0));
            Assert.IsTrue(_gm.TogglePrepStone(1));
            Assert.IsTrue(_gm.TogglePrepStone(2));
            Assert.IsTrue(_gm.TogglePrepStone(3), "4 槽已开：第 4 颗可镶嵌");
            Assert.IsFalse(_gm.TogglePrepStone(4), "4 槽已满：第 5 颗不能镶嵌");
            Assert.AreEqual(4, meta.EquippedCount);

            // 升满 3 级 → 6 槽；第 5 / 6 颗可镶嵌，第 4 级不可再升
            meta.talentPoints = 8;
            Assert.IsTrue(_gm.UpgradeTalent(TalentId.RuneSlot), "4 点升 2 级 → 5 槽");
            Assert.AreEqual(5, meta.UnlockedSlotCount);
            Assert.IsTrue(_gm.UpgradeTalent(TalentId.RuneSlot), "4 点升 3 级 → 6 槽");
            Assert.AreEqual(6, meta.UnlockedSlotCount, "满级 6 槽");
            Assert.AreEqual(MetaProgress.TalentRuneSlotMax, meta.TalentLevel(TalentId.RuneSlot));
            Assert.AreEqual(0, meta.TalentNextCost(TalentId.RuneSlot), "满级后没有下一级花费");
            meta.talentPoints = 99;
            Assert.IsFalse(_gm.UpgradeTalent(TalentId.RuneSlot), "满级后不能再升级");
            Assert.IsTrue(_gm.TogglePrepStone(4), "6 槽已开：第 5 颗可镶嵌");
            Assert.IsTrue(_gm.TogglePrepStone(5), "6 槽已开：第 6 颗可镶嵌");
            Assert.AreEqual(6, meta.EquippedCount, "6 槽镶满");
            Assert.AreEqual(6, SaveSystem.Load().UnlockedSlotCount, "重读存档仍为 6 槽");
            StringAssert.Contains("符石槽位 6", meta.TalentEffectText(TalentId.RuneSlot));
        }

        // ==================================================================
        // 112. v5.2 难度曲线：第一阶段（第一章）降低出怪数量与血量；章内各关难度起伏（非线性、有高峰与低谷）；
        //      武器成长曲线（弓箭 / 火枪均摊升级 ×1.00 → ×1.54）略慢于怪物成长（单只血量 ×2.05、关卡总耐久 ×3.56）
        // ==================================================================
        [Test]
        public void BalanceCurve_FirstChapterEased_NonLinearPerLevel_MonsterOutpacesWeapon()
        {
            // ---- 1) 第一阶段（第一章）整体更友好：1-1 出怪 34 只（旧 46）、血量 ×0.75，整章推进关 ≤ 44 只 / 血量 < 1.06 ----
            LevelDef lv11 = LevelDatabase.Levels[LevelDatabase.IndexOf(0, 0)];
            Assert.AreEqual(34, lv11.spawns.Count, "1-1 出怪 34 只（旧 46 只）");
            Assert.AreEqual(0.75f, lv11.enemyHpMul, 0.0001f, "1-1 怪物血量 ×0.75");
            Assert.AreEqual(0.85f, lv11.enemyDmgMul, 0.0001f, "1-1 怪物伤害 ×0.85");
            Assert.AreEqual(0.93f, LevelDatabase.Levels[LevelDatabase.IndexOf(0, 3)].enemyHpMul, 0.0001f, "1-4 防守关血量 ×0.93");
            for (int st = 0; st < 6; st++)
            {
                LevelDef d = LevelDatabase.Levels[LevelDatabase.IndexOf(0, st)];
                Assert.Less(d.enemyHpMul, 1.06f, "第一章各关血量倍率均低于旧版同关区间（旧 1.00–1.20）：" + d.Code);
                Assert.Less(d.enemyDmgMul, 1.10f, "第一章各关伤害倍率不高于旧版：" + d.Code);
                if (d.type == LevelType.Advance) Assert.LessOrEqual(d.spawns.Count, 44, "第一章推进关出怪不超过 44 只（旧 46）：" + d.Code);
            }
            // 1-1 盾兵占比也降低（新手只有两把初始枪械，盾兵正面减伤 50%）
            int shield11 = 0, total11 = 0;
            foreach (ZoneSpec z in lv11.zones)
                foreach (EnemyKind k in z.roster) { total11++; if (k == EnemyKind.Shield) shield11++; }
            Assert.LessOrEqual(shield11 * 100 / total11, 20, "1-1 盾兵占比不超过 20%，实测 " + shield11 + "/" + total11);

            // ---- 2) 每章各推进关的出怪数量互不相同，章内有高峰与低谷（不是线性 / 相同难度）----
            int[] advStages = { 0, 1, 2, 4, 5 };
            for (int ch = 0; ch < 3; ch++)
            {
                int prev = -1;
                for (int k = 0; k < advStages.Length; k++)
                {
                    int cur = LevelDatabase.Levels[LevelDatabase.IndexOf(ch, advStages[k])].spawns.Count;
                    if (k > 0) Assert.AreNotEqual(prev, cur, "同章相邻推进关不应是同一种出怪数量：" + (ch + 1) + "-" + (advStages[k] + 1));
                    prev = cur;
                }
            }
            // 1-3 → 1-5 高峰，1-6 回落
            float d13 = BalanceModel.DifficultyIndex(LevelDatabase.IndexOf(0, 2));
            float d15 = BalanceModel.DifficultyIndex(LevelDatabase.IndexOf(0, 4));
            float d16 = BalanceModel.DifficultyIndex(LevelDatabase.IndexOf(0, 5));
            Assert.Greater(d15, d13, "1-5 应是第一章推进关高峰（难度指数高于 1-3）");
            Assert.Less(d16, d15 * 0.9f, "1-6 是 1-5 之后的低谷（难度指数至少回落 10%）");
            // 2-1 回落 → 2-3 高峰 → 2-5 低谷 → 2-6 更高峰
            float d21 = BalanceModel.DifficultyIndex(LevelDatabase.IndexOf(1, 0));
            float d23 = BalanceModel.DifficultyIndex(LevelDatabase.IndexOf(1, 2));
            float d25 = BalanceModel.DifficultyIndex(LevelDatabase.IndexOf(1, 4));
            float d26 = BalanceModel.DifficultyIndex(LevelDatabase.IndexOf(1, 5));
            Assert.Greater(d23, d21 * 1.2f, "2-3 相对 2-1 明显抬升");
            Assert.Less(d25, d23 * 0.9f, "2-5 是 2-3 之后的低谷");
            Assert.Greater(d26, d23 * 1.05f, "2-6 是第二章最高峰");
            // 3-1 回落 → 3-3 高峰 → 3-5 低谷 → 3-6 最高峰
            float d31 = BalanceModel.DifficultyIndex(LevelDatabase.IndexOf(2, 0));
            float d33 = BalanceModel.DifficultyIndex(LevelDatabase.IndexOf(2, 2));
            float d35 = BalanceModel.DifficultyIndex(LevelDatabase.IndexOf(2, 4));
            float d36 = BalanceModel.DifficultyIndex(LevelDatabase.IndexOf(2, 5));
            Assert.Greater(d33, d31 * 1.2f, "3-3 相对 3-1 明显抬升");
            Assert.Less(d35, d33 * 0.9f, "3-5 是 3-3 之后的低谷");
            Assert.Greater(d36, d33, "3-6 是第三章最高峰");
            Assert.Less(d21, BalanceModel.DifficultyIndex(LevelDatabase.IndexOf(0, 4)), "2-1 在首领之后回落（低于 1-5）");
            Assert.Less(d31, d26, "3-1 在首领之后回落（低于 2-6）");

            // ---- 3) 武器成长曲线：进入 1-1 时弓箭 / 火枪 Lv1（×1.00），3-3 起双 Lv10（×1.54），逐关不下降 ----
            int bow, musket;
            BalanceModel.WeaponLevels(0, out bow, out musket);
            Assert.AreEqual(1, bow, "1-1 进入时弓箭 Lv1");
            Assert.AreEqual(1, musket, "1-1 进入时火枪 Lv1");
            Assert.AreEqual(1.00f, BalanceModel.WeaponMultiplier(0), 0.0001f, "1-1 进入时武器倍率 ×1.00");
            BalanceModel.WeaponLevels(LevelDatabase.IndexOf(2, 2), out bow, out musket);
            Assert.AreEqual(MetaProgress.MaxWeaponLv, bow, "3-3 进入时弓箭已满级");
            Assert.AreEqual(MetaProgress.MaxWeaponLv, musket, "3-3 进入时火枪已满级");
            Assert.AreEqual(1.54f, BalanceModel.WeaponMultiplier(LevelDatabase.IndexOf(2, 2)), 0.001f, "双 Lv10 → ×1.54");
            for (int i = 1; i < LevelDatabase.LevelCount; i++)
                Assert.GreaterOrEqual(BalanceModel.WeaponMultiplier(i), BalanceModel.WeaponMultiplier(i - 1) - 0.0001f, "武器成长曲线不应倒退：" + i);
            Assert.LessOrEqual(BalanceModel.WeaponMultiplier(LevelDatabase.LevelCount - 1), 1.54f + 0.0001f, "武器成长受 Lv10 上限约束（×1.54）");

            // ---- 4) 武器成长略低于怪物成长：每章从首关推进到最高推进关，怪物涨幅 > 武器涨幅 ----
            // 第一章 1-1 → 1-5、第二章 2-1 → 2-6、第三章 3-1 → 3-6
            int[] startIdx = { 0, 7, 14 };
            int[] peakIdx = { 4, 12, 19 };
            for (int c = 0; c < 3; c++)
            {
                float wRatio = BalanceModel.WeaponMultiplier(peakIdx[c]) / BalanceModel.WeaponMultiplier(startIdx[c]);
                float hpRatio = LevelDatabase.Levels[peakIdx[c]].enemyHpMul / LevelDatabase.Levels[startIdx[c]].enemyHpMul;
                float durRatio = BalanceModel.MonsterDurability(peakIdx[c]) / BalanceModel.MonsterDurability(startIdx[c]);
                Assert.Greater(hpRatio, wRatio, "第 " + (c + 1) + " 章：单只怪物血量涨幅应快于武器涨幅");
                Assert.Greater(durRatio, wRatio, "第 " + (c + 1) + " 章：关卡总耐久涨幅应快于武器涨幅");
            }
            float hpGrowth = LevelDatabase.Levels[19].enemyHpMul / LevelDatabase.Levels[0].enemyHpMul;   // 0.75 → 1.54
            float wGrowth = BalanceModel.WeaponMultiplier(19) / BalanceModel.WeaponMultiplier(0);        // 1.00 → 1.54
            float durGrowth = BalanceModel.MonsterDurability(19) / BalanceModel.MonsterDurability(0);
            Assert.Greater(hpGrowth, wGrowth, "全流程：单只怪物血量成长 ×2.05 快于武器成长 ×1.54");
            Assert.LessOrEqual(hpGrowth, wGrowth * 1.45f, "怪物单只血量只比武器快约四成（略快，而非失控）");
            Assert.Greater(durGrowth, wGrowth, "全流程：关卡总耐久成长 ×3.56 快于武器成长");
            Assert.LessOrEqual(durGrowth, wGrowth * 2.5f, "关卡总耐久涨幅控制在武器涨幅的 2.5 倍以内");
            Assert.LessOrEqual(BalanceModel.DifficultyIndex(19) / BalanceModel.DifficultyIndex(0), 2.5f,
                "3-6 相对 1-1 的等效清关压力不超过 2.5 倍（维持有难度但不至于打不动）");

            // ---- 5) 首领本体倍率保持与图鉴一致（与杂兵倍率分离，不受逐关曲线影响） ----
            Assert.AreEqual(1.00f, LevelDatabase.Levels[6].bossHpMul, 0.0001f);
            Assert.AreEqual(1.14f, LevelDatabase.Levels[13].bossHpMul, 0.0001f);
            Assert.AreEqual(1.28f, LevelDatabase.Levels[20].bossHpMul, 0.0001f);
            Assert.AreEqual(1.00f, LevelDatabase.Levels[6].bossDmgMul, 0.0001f);
            Assert.AreEqual(1.10f, LevelDatabase.Levels[13].bossDmgMul, 0.0001f);
            Assert.AreEqual(1.20f, LevelDatabase.Levels[20].bossDmgMul, 0.0001f);
        }

        // ==================================================================
        // 113. v5.3 烟花炮穿透削减：每穿透 1 个敌人后续伤害 −10%；v5.5 最低保留初始伤害 30%（原 50%）
        //      （路径爆炸 / 终点爆炸 / 连环爆共用当前穿透倍率；第 1 个敌人 = 初始伤害 22，第 13 个起封底 6.6）
        // ==================================================================
        [UnityTest]
        public IEnumerator Firework_PenetrationDecay_10PercentEach_Min30Percent()
        {
            // 纯公式：1 / 0.9 / 0.81 / 0.729 / … 到 0.3 封底（0.9^11 ≈ 0.3138 > 0.3，0.9^12 ≈ 0.2824 → 封底）
            Assert.AreEqual(1.00f, Projectile.FireworkPenetrationMul(0), 0.0001f);
            Assert.AreEqual(0.90f, Projectile.FireworkPenetrationMul(1), 0.0001f);
            Assert.AreEqual(0.81f, Projectile.FireworkPenetrationMul(2), 0.0001f);
            Assert.AreEqual(0.729f, Projectile.FireworkPenetrationMul(3), 0.0001f);
            Assert.AreEqual(Mathf.Pow(0.9f, 7), Projectile.FireworkPenetrationMul(7), 0.0001f, "第 8 个目标仍是 ×0.9^7 ≈ 0.478");
            Assert.AreEqual(Mathf.Pow(0.9f, 11), Projectile.FireworkPenetrationMul(11), 0.0001f, "第 12 个目标仍是 ×0.9^11 ≈ 0.314");
            Assert.AreEqual(0.30f, Projectile.FireworkPenetrationMul(12), 0.0001f, "第 13 个目标触及下限 30%");
            Assert.AreEqual(0.30f, Projectile.FireworkPenetrationMul(20), 0.0001f, "再多穿透也保持 30% 下限");
            Assert.AreEqual(22f * 0.9f, 22f * Projectile.FireworkPenetrationMul(1), 0.01f);

            yield return Boot();
            yield return StartCleanLevel(0);
            Enemy.DestroyAll();
            yield return null;

            WeaponDef fw = WeaponDatabase.Guns[4];
            float baseDmg = fw.damage * Projectile.FireworkDamageMul;   // 22
            // 1-1 左侧连续地面 [-6, 22]：从 x=2.9 起每 2.6 格放 1 个射手（间距 2.6 − 碰撞半宽 0.41 = 2.19 > 路径爆炸半径 1.8，不会被邻位爆炸波及）
            Vector2 origin = new Vector2(0.5f, 0.58f);

            const int n = 8;
            const float spacing = 2.6f;
            Enemy[] line = new Enemy[n];
            for (int i = 0; i < n; i++)
            {
                Enemy e = Enemy.Spawn(EnemyKind.Shooter, new Vector2(2.9f + i * spacing, 0f));
                e.Health.Init(500f);
                Rigidbody2D rb = e.GetComponent<Rigidbody2D>();
                rb.bodyType = RigidbodyType2D.Kinematic;
                rb.constraints = RigidbodyConstraints2D.FreezeAll;   // 冻结位置：不追击、不移动
                rb.SetVelocity(Vector2.zero);
                SetPrivateField(e, "_shootTimer", 999f);   // 防止射手反击干扰测试
                line[i] = e;
            }
            yield return null;

            Projectile.Launch(fw, origin, Vector2.right, false, 1f,
                false, false, null, 1f, 1f, false, false, false, false);
            yield return new WaitForSeconds(1.8f);

            for (int i = 0; i < n; i++)
            {
                float expectDmg = baseDmg * Projectile.FireworkPenetrationMul(i);
                Assert.AreEqual(500f - expectDmg, line[i].Health.currentHp, 0.25f,
                    "第 " + (i + 1) + " 个被穿透的敌人应受 " + expectDmg.ToString("0.00") + " 伤害");
            }
            Assert.AreEqual(baseDmg * Mathf.Pow(0.9f, n - 1), baseDmg * Projectile.FireworkPenetrationMul(n - 1), 0.001f,
                "第 8 个敌人受 22 × 0.9^7 ≈ 10.52（v5.5 下限 30% 即 6.6，尚未封底）");
            Assert.AreEqual(6.6f, baseDmg * Projectile.FireworkPenetrationMul(12), 0.001f, "穿透 12 个后封底 30% = 22 × 0.3 = 6.6");
        }

        // ==================================================================
        // 114. v5.3 射手追击：射程内没有玩家时主动向玩家推进（不再刷新后站桩不动），
        //      追到约 6.5 格停步距离后停下开火；玩家再次跑远则继续追
        // ==================================================================
        [UnityTest]
        public IEnumerator Shooter_ChasesPlayerWhenOutOfRange_ThenStopsAndFires()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            MovePlayerAway(2f);
            yield return null;

            Enemy shooter = Enemy.Spawn(EnemyKind.Shooter, new Vector2(20f, 0f));
            yield return null;
            Assert.Greater(Mathf.Abs(shooter.transform.position.x - p.transform.position.x), Enemy.ShooterRangeX,
                "初始距离 18 格 > 射手射程 11 格");

            // 1) 射程外：不应原地停下等玩家，也不应立即开火
            float t0 = Time.time;
            while (Time.time - t0 < 0.9f) { p.Health.Heal(100f); yield return null; }
            Assert.Less(shooter.transform.position.x, 20f - 1.2f, "射程外的射手应主动朝玩家方向移动");
            Assert.AreEqual(0, Object.FindObjectsOfType<Projectile>().Length, "还在射程外时不应开火");

            // 2) 一路追到离玩家约 6.5 格（仍在 11 格射程内）停下
            t0 = Time.time;
            while (Time.time - t0 < 9f)
            {
                p.Health.Heal(100f);
                if (Mathf.Abs(shooter.transform.position.x - (p.transform.position.x + Enemy.ShooterChaseStopDist)) < 0.35f) break;
                yield return null;
            }
            float stopX = shooter.transform.position.x;
            Assert.Less(Mathf.Abs(stopX - (2f + Enemy.ShooterChaseStopDist)), 0.7f,
                "射手应追到离玩家约 6.5 格处停下（实际 x=" + stopX.ToString("0.00") + "）");
            Assert.IsTrue(shooter.IsAlive && shooter.transform.position.y > -0.3f, "追击过程中不应掉出平台");

            // 停在附近后保持站位并开始攻击玩家
            yield return new WaitForSeconds(0.3f);
            Assert.Less(Mathf.Abs(shooter.transform.position.x - stopX), 0.35f, "进入射程后应就近停下，不再继续贴近");
            p.Health.Init(100f);
            bool hit = false;
            t0 = Time.time;
            while (Time.time - t0 < 4f)
            {
                if (p.Health.currentHp < 99.5f) { hit = true; break; }
                yield return null;
            }
            Assert.IsTrue(hit, "追到射程内停下后应向玩家开火并命中");
            Assert.Less(Mathf.Abs(shooter.transform.position.x - stopX), 0.35f, "开火期间保持停步位置");

            // 3) 玩家再次跑远（到射程外）→ 射手继续追到新的停步位置
            MovePlayerAway(-2f);
            yield return null;
            t0 = Time.time;
            while (Time.time - t0 < 7f)
            {
                p.Health.Heal(100f);
                if (Mathf.Abs(shooter.transform.position.x - (-2f + Enemy.ShooterChaseStopDist)) < 0.35f) break;
                yield return null;
            }
            Assert.Less(Mathf.Abs(shooter.transform.position.x - (-2f + Enemy.ShooterChaseStopDist)), 0.7f,
                "玩家跑远后射手应继续追击到新的停步位置（实际 x=" + shooter.transform.position.x.ToString("0.00") + "）");
        }

        // ==================================================================
        // 115. v5.3 可破坏高台：玩家站在高台顶面时，该高台不再阻挡远程怪物的攻击（子弹可穿过高台命中台上玩家）；
        //      玩家不在台上时高台仍作为掩体挡弹（测试 103）
        // ==================================================================
        [UnityTest]
        public IEnumerator BreakablePlatform_DoesNotBlockRangedAttacks_WhenPlayerStandsOnTop()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            LevelDef def = _gm.Level.Def;

            // 1-1 的可破坏高台：x=18.5，顶面 4.4，宽 4
            PlatformSpec high = null;
            foreach (PlatformSpec pl in def.platforms) if (pl.breakable) { high = pl; break; }
            Assert.IsNotNull(high, "1-1 应有 1 块可破坏高台");
            float topY = high.y + high.height * 0.5f;

            // 玩家站上高台顶面
            p.transform.position = new Vector3(high.x, topY + PlayerController.Height * 0.5f + 0.03f, 0f);
            p.GetComponent<Rigidbody2D>().SetVelocity(Vector2.zero);
            yield return new WaitForSeconds(0.35f);
            Assert.IsTrue(p.IsGrounded, "玩家应站稳在高台顶面");
            Assert.IsTrue(p.OnElevatedPlatform, "站在可破坏高台上应处于高地平台状态");

            // 高台正下方的地面射手（同一 x，垂直差 ≈ 4.4 < 5.0 垂直射程）：修改前会被高台挡住子弹 / 视线
            Enemy shooter = Enemy.Spawn(EnemyKind.Shooter, new Vector2(high.x, 0f));
            yield return null;
            Assert.IsNotNull(shooter);
            p.Health.Init(100f);
            float hp0 = p.Health.currentHp;

            bool hit = false;
            float t0 = Time.time;
            while (Time.time - t0 < 5f)
            {
                if (p.Health.currentHp < hp0 - 0.5f) { hit = true; break; }
                yield return null;
            }
            Assert.IsTrue(hit, "玩家站在可破坏高台顶面时，远程怪物的攻击不应再被高台阻挡（应能被命中）");
            float expectDmg = Enemy.ShooterBulletDamage * def.enemyDmgMul;
            Assert.AreEqual(hp0 - expectDmg, p.Health.currentHp, 0.6f, "命中伤害应为射手子弹 12 × 1-1 伤害倍率 0.85 = 10.2");

            // 敌方子弹穿过高台不会损坏高台（只有玩家子弹会累计破坏度）
            BreakablePlatform bp = null;
            foreach (BreakablePlatform b in BreakablePlatform.All) if (Mathf.Abs(b.transform.position.x - high.x) < 0.2f) bp = b;
            Assert.IsNotNull(bp, "高台仍应存在");
            Assert.AreEqual(BreakablePlatform.DefaultMaxHp, bp.hp, 0.001f, "敌方子弹穿过高台不会破坏高台");
        }

        // ==================================================================
        // 116. 屏幕外不攻击（v5.4）：飞行怪在屏幕外时不朝玩家开火，进入镜头范围后才攻击；
        //      悬停高度不超过镜头上沿（从上方飞入也一定能出现在屏幕内）
        // ==================================================================
        [UnityTest]
        public IEnumerator Enemies_OutsideScreen_DoNotAttack_UntilVisible()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            MovePlayerAway(10f);
            yield return null;
            yield return null;
            CameraFollow.Instance.SnapToTarget();
            yield return null;

            Camera cam = Camera.main;
            float halfH = cam.orthographicSize;
            float halfW = halfH * Mathf.Max(0.1f, cam.aspect);
            Vector3 camPos = cam.transform.position;
            float camRight = camPos.x + halfW;
            float camTop = camPos.y + halfH;

            p.Health.Init(100f);
            float hp0 = p.Health.currentHp;

            // ---- 1) 屏幕右侧外的飞行怪：强制立刻到点，但仍在屏幕外 → 不应开火 ----
            Enemy off = Enemy.Spawn(EnemyKind.Flyer, new Vector2(camRight + 4f, camPos.y + 1f));
            yield return null;
            Assert.IsNotNull(off);
            Assert.IsFalse(off.IsVisibleOnScreen(), "飞行怪应位于屏幕外（x=" + off.transform.position.x.ToString("0.00") + ", 屏幕右边界=" + camRight.ToString("0.00") + "）");
            SetPrivateField(off, "_shootTimer", 0.02f);

            float t0 = Time.time;
            while (Time.time - t0 < 0.7f)
            {
                if (off != null && off.IsVisibleOnScreen()) break;   // 若已飞进屏幕则提前结束（右边界外 4 格，0.7 秒最多飞 1.7 格）
                Assert.AreEqual(hp0, p.Health.currentHp, 0.001f, "屏幕外的飞行怪不应攻击玩家（不应掉血）");
                if (off == null || !off.IsAlive) break;
                yield return null;
            }
            Assert.IsTrue(off != null && off.IsAlive, "飞行怪应存活");
            Assert.IsFalse(off.IsVisibleOnScreen(), "0.7 秒内飞行怪仍应在屏幕外（速度 2.4）");

            // ---- 2) 飞入屏幕后才开火：命中玩家时飞行怪必须在屏幕内 ----
            bool hit = false, hitWhileOffscreen = false;
            float t1 = Time.time;
            while (Time.time - t1 < 12f)
            {
                if (off == null || !off.IsAlive) break;
                if (p.Health.currentHp < hp0 - 0.01f)
                {
                    if (off.IsVisibleOnScreen()) hit = true;
                    else hitWhileOffscreen = true;
                    break;
                }
                yield return null;
            }
            Assert.IsFalse(hitWhileOffscreen, "飞行怪在屏幕外不应命中玩家");
            Assert.IsTrue(hit, "飞行怪进入屏幕后应开火并命中玩家");
            Assert.IsTrue(off.IsVisibleOnScreen(), "命中发生时飞行怪应在屏幕内");

            // ---- 3) 从屏幕上方外侧飞入的飞行怪：悬停高度被镜头上沿限制，会进入屏幕内再攻击 ----
            Enemy top = Enemy.Spawn(EnemyKind.Flyer, new Vector2(p.transform.position.x + 2.5f, camTop + 2.5f));
            yield return null;
            Assert.IsNotNull(top);
            Assert.IsFalse(top.IsVisibleOnScreen(), "从上方外侧出现的飞行怪初始应在屏幕外");
            SetPrivateField(top, "_shootTimer", 0.02f);

            bool entered = false, attackedAbove = false;
            float aboveMargin = 99f;
            float t2 = Time.time;
            while (Time.time - t2 < 6f)
            {
                if (top == null || !top.IsAlive) break;
                if (top.IsVisibleOnScreen()) entered = true;
                if (entered && top.IsFlyerBobbing)
                {
                    attackedAbove = true;
                    aboveMargin = top.transform.position.y - (Camera.main.transform.position.y + Camera.main.orthographicSize);
                    break;
                }
                yield return null;
            }
            Assert.IsTrue(entered, "从屏幕上方外侧飞入的飞行怪应下降到镜头可见范围内");
            Assert.IsTrue(attackedAbove, "飞行怪进入屏幕后才开始攻击动作（上下飞）");
            Assert.LessOrEqual(aboveMargin, 0.001f, "飞行怪在屏幕内才开始攻击动作，不会留在镜头上沿外攻击（相对镜头上沿 " + aboveMargin.ToString("0.00") + "）");
        }


        // ==================================================================
        // 117. v5.5 飞行自爆兵被击杀时也会自爆：对范围内的玩家与附近怪物造成同样伤害（只炸一次），
        //      并会把邻近的另一只自爆兵引爆成连锁；远离玩家时被击落不会伤到玩家
        // ==================================================================
        [UnityTest]
        public IEnumerator Bomber_ExplodesWhenKilled_DamagesPlayerAndMonsters()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            MovePlayerAway(8f);
            yield return null;
            yield return null;

            float blast = Enemy.BomberBlastDamage * LevelDatabase.Levels[0].enemyDmgMul;   // 1-1：26 × 0.85 = 22.1

            // ---- 1) 在玩家爆炸范围内被击落 → 玩家与附近怪物都吃自爆伤害 ----
            p.Health.Init(100f);
            Enemy bystander = Enemy.Spawn(EnemyKind.Shooter, new Vector2(9.2f, 0f));
            bystander.Health.Init(500f);
            Rigidbody2D brb = bystander.GetComponent<Rigidbody2D>();
            brb.bodyType = RigidbodyType2D.Kinematic;
            brb.constraints = RigidbodyConstraints2D.FreezeAll;
            SetPrivateField(bystander, "_shootTimer", 999f);

            Enemy bomber = Enemy.Spawn(EnemyKind.Bomber, new Vector2(9.3f, 2.2f));
            yield return null;
            Assert.IsNotNull(bomber);
            Assert.IsTrue(bomber.IsBomber && bomber.IsAlive, "应为存活的飞行自爆兵");
            Rigidbody2D rb = bomber.GetComponent<Rigidbody2D>();
            rb.constraints = RigidbodyConstraints2D.FreezeAll;   // 固定在空中，先不贴到玩家身上
            yield return null;
            Assert.IsFalse(bomber.IsBomberAttached, "击落前尚未贴附进入引信");
            Assert.AreEqual(100f, p.Health.currentHp, 0.01f, "击落前玩家满血");

            bomber.TakeDamage(9999f, DamageSource.Gun, 0f);
            yield return null;
            Assert.IsTrue(bomber == null || !bomber.IsAlive, "被击杀的自爆兵应死亡");
            Assert.AreEqual(100f - blast, p.Health.currentHp, 0.05f, "被击杀时自爆：爆炸范围内的玩家受到自爆伤害（" + blast.ToString("0.0") + "）");
            Assert.AreEqual(500f - blast, bystander.Health.currentHp, 0.05f, "被击杀时自爆：附近的怪物同样受到自爆伤害");

            float after = p.Health.currentHp;
            yield return new WaitForSeconds(0.4f);
            Assert.AreEqual(after, p.Health.currentHp, 0.01f, "只自爆一次，不会重复结算");

            // ---- 2) 远离玩家时被击落：只炸到附近怪物，玩家不受影响 ----
            Enemy.DestroyAll();
            yield return null;
            yield return new WaitForSeconds(0.5f);   // 等受击无敌帧结束
            MovePlayerAway(6f);
            p.Health.Init(100f);
            yield return null;

            Enemy farBystander = Enemy.Spawn(EnemyKind.Shooter, new Vector2(17.2f, 0f));
            farBystander.Health.Init(500f);
            Rigidbody2D frb = farBystander.GetComponent<Rigidbody2D>();
            frb.bodyType = RigidbodyType2D.Kinematic;
            frb.constraints = RigidbodyConstraints2D.FreezeAll;
            SetPrivateField(farBystander, "_shootTimer", 999f);

            Enemy farBomber = Enemy.Spawn(EnemyKind.Bomber, new Vector2(17.0f, 2.0f));
            yield return null;
            Rigidbody2D frb2 = farBomber.GetComponent<Rigidbody2D>();
            frb2.constraints = RigidbodyConstraints2D.FreezeAll;
            yield return null;
            farBomber.TakeDamage(9999f, DamageSource.Other, 0f);
            yield return null;
            Assert.IsTrue(farBomber == null || !farBomber.IsAlive, "远处被击杀的自爆兵同样死亡并自爆");
            Assert.AreEqual(100f, p.Health.currentHp, 0.01f, "爆炸范围外的玩家不受伤");
            Assert.AreEqual(500f - blast, farBystander.Health.currentHp, 0.05f, "附近怪物仍被波及");

            // ---- 3) 连锁引爆：击杀一只自爆兵 → 爆炸波及邻近的另一只自爆兵 → 它也被击杀并再次自爆 ----
            Enemy.DestroyAll();
            yield return null;
            Enemy chainBys = Enemy.Spawn(EnemyKind.Shooter, new Vector2(15.4f, 0f));
            chainBys.Health.Init(500f);
            Rigidbody2D crb = chainBys.GetComponent<Rigidbody2D>();
            crb.bodyType = RigidbodyType2D.Kinematic;
            crb.constraints = RigidbodyConstraints2D.FreezeAll;
            SetPrivateField(chainBys, "_shootTimer", 999f);

            Enemy bA = Enemy.Spawn(EnemyKind.Bomber, new Vector2(14.4f, 2.2f));
            Enemy bB = Enemy.Spawn(EnemyKind.Bomber, new Vector2(15.2f, 2.2f));
            yield return null;
            bA.GetComponent<Rigidbody2D>().constraints = RigidbodyConstraints2D.FreezeAll;
            bB.GetComponent<Rigidbody2D>().constraints = RigidbodyConstraints2D.FreezeAll;
            yield return null;
            Assert.IsTrue(bA.IsAlive && bB.IsAlive, "两只自爆兵初始都存活");
            Assert.Less(Enemy.BomberBaseHp * LevelDatabase.Levels[0].enemyHpMul, blast, "自爆兵血量低于一次自爆伤害（会被连锁炸死）");

            bA.TakeDamage(9999f, DamageSource.Gun, 0f);
            yield return null;
            Assert.IsTrue(bA == null || !bA.IsAlive, "被击杀的第一只自爆兵死亡");
            Assert.IsTrue(bB == null || !bB.IsAlive, "邻近的第二只自爆兵被爆炸波及也应死亡并自爆");
            Assert.AreEqual(500f - blast * 2f, chainBys.Health.currentHp, 0.2f, "连锁两次自爆对附近怪物共造成 2 倍自爆伤害");
        }

        // ==================================================================
        // 118. v5.5 飞行怪占比适当提高：推进关名册（第二 / 三章）约 24%（原 18% / 16%）、
        //      防守池 14% → 24%、生存池第 1 波起提高且上限 22% → 28%；第一章仍不出飞行怪
        // ==================================================================
        [UnityTest]
        public IEnumerator FlyerShare_Increased_InAdvanceDefendAndSurvival()
        {
            yield return Boot();

            // ---- 1) 推进关名册：去掉最后战区末尾 6 只固定压力波后统计 ----
            for (int ch = 1; ch <= 2; ch++)
            {
                int flyers = 0, total = 0;
                for (int st = 0; st < LevelDatabase.StagesPerChapter; st++)
                {
                    LevelDef lv = LevelDatabase.Levels[LevelDatabase.IndexOf(ch, st)];
                    if (lv.type != LevelType.Advance) continue;
                    for (int z = 0; z < lv.zones.Count; z++)
                    {
                        ZoneSpec zone = lv.zones[z];
                        int usable = zone.roster.Count - (z == lv.zones.Count - 1 ? 6 : 0);
                        for (int i = 0; i < usable; i++)
                        {
                            total++;
                            if (zone.roster[i] == EnemyKind.Flyer) flyers++;
                        }
                    }
                }
                float ratio = flyers / (float)total;
                Assert.Greater(ratio, 0.19f, "第 " + (ch + 1) + " 章推进关飞行怪占比应提高到约 24%（实际 " + ratio.ToString("0.0%") + "，原 16–18%）");
                Assert.Less(ratio, 0.30f, "第 " + (ch + 1) + " 章推进关飞行怪占比应只是适当增加（实际 " + ratio.ToString("0.0%") + "）");
            }

            // ---- 2) 防守关出怪池（2-4：允许飞行怪、不允许自爆兵）----
            MethodInfo pickDefend = typeof(LevelManager).GetMethod("RandomDefendKind", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(pickDefend, "应存在 RandomDefendKind");
            _gm.StartLevel(LevelDatabase.IndexOf(1, 3));   // 2-4
            yield return null;
            const int DN = 3000;
            int dFlyer = 0;
            for (int i = 0; i < DN; i++)
                if ((EnemyKind)pickDefend.Invoke(_gm.Level, null) == EnemyKind.Flyer) dFlyer++;
            float dRatio = dFlyer / (float)DN;
            Assert.Greater(dRatio, 0.20f, "防守关飞行怪占比应提高到约 24%（实际 " + dRatio.ToString("0.0%") + "，原 14%）");
            Assert.Less(dRatio, 0.28f, "防守关飞行怪占比不应过高（实际 " + dRatio.ToString("0.0%") + "）");

            // ---- 3) 生存模式出怪池（第 20 波，飞行怪占比达到上限 28%，原上限 22%）----
            MethodInfo pickSurv = typeof(LevelManager).GetMethod("RandomSurvivalKind", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(pickSurv, "应存在 RandomSurvivalKind");
            _gm.EnterHub();
            yield return null;
            _gm.StartSurvival();
            yield return null;
            const int SN = 3000;
            int sFlyer = 0;
            for (int i = 0; i < SN; i++)
                if ((EnemyKind)pickSurv.Invoke(_gm.Level, new object[] { 20 }) == EnemyKind.Flyer) sFlyer++;
            float sRatio = sFlyer / (float)SN;
            Assert.Greater(sRatio, 0.24f, "生存模式高波次飞行怪占比应提高到约 28%（实际 " + sRatio.ToString("0.0%") + "，原上限 22%）");
            Assert.Less(sRatio, 0.32f, "生存模式飞行怪占比不应过高（实际 " + sRatio.ToString("0.0%") + "）");
        }

        // ==================================================================
        // 119. v5.5 防守关空中入场左右双侧：传左侧边缘时空中怪可从左侧 / 右侧外侧高处随机入场；
        //      挑战模式 / 推进关不传左侧边缘时仍只从上方或右侧高处入场
        // ==================================================================
        [UnityTest]
        public IEnumerator Defend_AirSpawns_FromBothSides_OthersRightOnly()
        {
            yield return Boot();
            _gm.StartLevel(LevelDatabase.IndexOf(1, 3));   // 2-4 防守关
            yield return null;
            MethodInfo roll = typeof(LevelManager).GetMethod("RollAirPos", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(roll, "应存在 RollAirPos");
            const float width = 26f;
            const float rightEdge = width - 1.2f;

            int leftHigh = 0, rightHigh = 0;
            for (int i = 0; i < 400; i++)
            {
                Vector2 pos = (Vector2)roll.Invoke(_gm.Level, new object[] { true, 1.2f, rightEdge, rightEdge, 1.2f });
                if (pos.x < 0.0f) leftHigh++;
                if (pos.x > rightEdge + 1.0f) rightHigh++;
            }
            Assert.Greater(leftHigh, 30, "防守关空中怪应能从左侧外侧高处入场（实际 " + leftHigh + " / 400）");
            Assert.Greater(rightHigh, 30, "防守关空中怪仍可从右侧外侧高处入场（实际 " + rightHigh + " / 400）");
            Assert.Less(leftHigh + rightHigh, 400, "仍有一半空中怪从屏幕上方入场");

            int legacyLeft = 0;
            for (int i = 0; i < 200; i++)
            {
                Vector2 pos = (Vector2)roll.Invoke(_gm.Level, new object[] { true, 1.2f, rightEdge, rightEdge, float.NaN });
                if (pos.x < 0.0f) legacyLeft++;
            }
            Assert.AreEqual(0, legacyLeft, "未开启双侧（挑战模式 / 推进关）时空中怪仍不会从左侧入场");

            // 防守关等级类型判定：章节防守关开启双侧；挑战竞技场保持单侧
            PropertyInfo bothProp = typeof(LevelManager).GetProperty("DefendSpawnsBothSides", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(bothProp, "应存在 DefendSpawnsBothSides");
            Assert.AreEqual(true, (bool)bothProp.GetValue(_gm.Level, null), "章节防守关应开启左右双侧出怪");
            _gm.EnterHub();
            yield return null;
            _gm.StartSurvival();
            yield return null;
            Assert.AreEqual(false, (bool)bothProp.GetValue(_gm.Level, null), "生存挑战竞技场保持只从右侧出怪");
        }


        // ==================================================================
        // 120. v5.6 投掷物飞行速度 ×1.5：轨迹 / 落点 / 准星交点不变，飞行时间缩短为 1/1.5
        //      （炸药与寒霜/磐岩/毒药法术瓶共用同一套 ThrowSolver 解）
        // ==================================================================
        [UnityTest]
        public IEnumerator ThrownProjectiles_FlightSpeed_1_5x_SameArc()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            LevelManager level = _gm.Level;
            MovePlayerAway(8f);
            yield return null;

            Assert.AreEqual(1.5f, ThrowSolver.FlightSpeedMul, 0.0001f, "投掷物飞行速度倍率应为 1.5 倍");

            WeaponDef bomb = WeaponDatabase.Guns[3];
            float g = 9.81f * bomb.gravityScale;
            Vector2 origin = PlayerController.Instance.ThrowOrigin;
            Vector2 cursor = new Vector2(14f, 1.2f);
            ThrowSolver.Solution sol = level.ResolveThrow(origin, cursor, g);

            // 原始（未加速）解：同一准星的基准时刻 tC 与初速度
            float rawTC;
            Vector2 rawV = ThrowSolver.SolveThroughCursor(origin, cursor, g, out rawTC);
            Assert.AreEqual(rawTC / ThrowSolver.FlightSpeedMul, sol.cursorTime, 0.002f,
                "飞到准星的时间应缩短为原来的 1/1.5（原 " + rawTC.ToString("0.000") + " 秒 → " + sol.cursorTime.ToString("0.000") + " 秒）");
            Assert.AreEqual(g * ThrowSolver.FlightSpeedMul * ThrowSolver.FlightSpeedMul, sol.gravity, 0.01f,
                "重力按 k² 放大以保持同一抛物线形状");

            // 轨迹形状完全一致：加速解在 t 时刻的位置 = 原始解在 t × 1.5 时刻的位置
            for (int i = 0; i <= 6; i++)
            {
                float u = i / 6f;
                Vector2 fast = ThrowSolver.PositionAt(sol.origin, sol.velocity, sol.gravity, sol.cursorTime * u);
                Vector2 slow = ThrowSolver.PositionAt(origin, rawV, g, rawTC * u);
                Assert.AreEqual(slow.x, fast.x, 0.002f, "加速前后准星前弧线 x 应一致");
                Assert.AreEqual(slow.y, fast.y, 0.002f, "加速前后准星前弧线 y 应一致");
            }
            Assert.IsTrue(sol.cursorOnArc, "加速后仍精确穿过准星");
            Assert.AreEqual(0f, sol.landing.y, 0.01f, "落点仍在地面顶面（不变）");
            Assert.Greater(sol.landing.x, cursor.x, "落点仍在准星右下方（不变）");
            Vector2 atLanding = ThrowSolver.PositionAt(sol.origin, sol.velocity, sol.gravity, sol.flightTime);
            Assert.AreEqual(sol.landing.x, atLanding.x, 0.003f, "加速后到达落点的时刻仍在落点上（x）");
            Assert.AreEqual(sol.landing.y, atLanding.y, 0.003f, "加速后到达落点的时刻仍在落点上（y）");
            Assert.Less(sol.flightTime, 1.4f, "最远掷程的飞行时间应明显短于旧版 1.9 秒上限");

            // 实际法术瓶的滞空时间 = 加速后的解（与解算一致）
            Enemy.DestroyAll();
            MovePlayerAway(16f);
            yield return null;
            Vector2 frostCursor = new Vector2(20f, 0.6f);
            Vector2 fOrigin = PlayerController.Instance.ThrowOrigin;
            ThrowSolver.Solution frostSol = level.ResolveThrow(fOrigin, frostCursor, SpellDatabase.ThrowGravity);
            float rawFrostTC = ThrowSolver.CursorFlightTime(fOrigin, frostCursor, SpellDatabase.ThrowGravity);
            Assert.Less(frostSol.flightTime, rawFrostTC, "加速后的法术瓶飞行时间应短于原始解");
            SpellCaster caster = SelectSpell(SpellId.Frost);
            Assert.IsTrue(caster.TryCast(frostCursor), "寒霜应施放成功");
            Assert.AreEqual(1, SpellBottle.All.Count);
            Assert.AreEqual(frostSol.flightTime, SpellBottle.All[0].FlightTime, 0.001f, "法术瓶滞空时间 = 加速后的解");
            yield return new WaitForSeconds(frostSol.flightTime + SpellDatabase.FrostFormDelay + 0.25f);
            Assert.AreEqual(1, Iceberg.All.Count, "加速后法术瓶仍按原落点正常结算法术");
        }

        // ==================================================================
        // 121. 弓箭满级被动：箭矢可无限穿透（所有目标按箭矢自身伤害结算，v5.8 移除首目标 150%）；
        //      每次射击额外射出 2 支无限穿透箭矢（v5.8：各 25% 普通箭矢伤害，原 100%），与主箭成上下 30° 分散
        // ==================================================================
        [UnityTest]
        public IEnumerator Bow_MaxPassive_InfinitePierce_ExtraArrows25Percent_30Deg()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            MetaProgress meta = _gm.Meta;
            PlayerController p = PlayerController.Instance;
            PlayerShooter shooter = PlayerShooter.Instance;
            MethodInfo fireGun = typeof(PlayerShooter).GetMethod("FireGun", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(fireGun, "应存在 FireGun 方法");
            FieldInfo velField = typeof(Projectile).GetField("_velocity", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(velField, "应能读取投掷物初速度 _velocity");

            WeaponDef bow = WeaponDatabase.Guns[0];
            Assert.AreEqual(30f, WeaponDatabase.BowMaxPassiveSpreadDeg, 0.0001f, "额外箭矢与主箭成上下 30°");
            Assert.AreEqual(2f, WeaponDatabase.BowMaxPassiveExtraCount, 0.0001f, "额外 2 支箭矢");
            Assert.AreEqual(0.25f, WeaponDatabase.BowMaxPassiveExtraDamageMul, 0.0001f, "v5.8：额外箭矢只造成原箭矢 25% 伤害（原 100%）");
            Assert.IsNull(typeof(Projectile).GetProperty("FirstHitDamageMul"), "v5.8：已移除「首个目标 150%」机制");
            Assert.IsNull(typeof(WeaponDatabase).GetField("BowMaxPassiveFirstHitMul"), "v5.8：首目标倍率常量已移除");

            // ---- 1) 未满级对照：只射 1 支普通箭，命中首个目标即停止 ----
            MovePlayerAway(6f);
            yield return null;
            Enemy.DestroyAll();
            yield return null;
            Enemy first0 = Enemy.Spawn(EnemyKind.Shooter, new Vector2(10f, 0f));
            Enemy second0 = Enemy.Spawn(EnemyKind.Shooter, new Vector2(13f, 0f));
            first0.Health.Init(500f); second0.Health.Init(500f);
            foreach (Enemy e in new[] { first0, second0 })
            {
                Rigidbody2D rb = e.GetComponent<Rigidbody2D>();
                rb.bodyType = RigidbodyType2D.Kinematic; rb.constraints = RigidbodyConstraints2D.FreezeAll;
                SetPrivateField(e, "_shootTimer", 999f);
            }
            yield return null;
            meta.weaponLevels[0] = 1;
            shooter = SelectWeapon(0);
            SetPrivateField(shooter, "_aimDir", Vector2.right);
            fireGun.Invoke(shooter, new object[] { bow, new Vector2(14f, 0.6f) });
            Projectile[] lv1Shots = Object.FindObjectsOfType<Projectile>();
            Assert.AreEqual(1, lv1Shots.Length, "未满级弓箭每次只射 1 支箭");
            Assert.IsFalse(lv1Shots[0].IsInfinitePierce, "未满级弓箭不无限穿透");
            yield return new WaitForSeconds(0.6f);
            Assert.AreEqual(500f - bow.damage, first0.Health.currentHp, 0.05f, "未满级：首目标吃普通 6 伤害");
            Assert.AreEqual(500f, second0.Health.currentHp, 0.05f, "未满级：箭矢停在首个目标，不会打到后面的敌人");

            // ---- 2) 满级被动：一次射出 3 支箭（主箭 + 上下 30° 两支额外箭矢）----
            meta.weaponLevels[0] = MetaProgress.MaxWeaponLv;
            Enemy.DestroyAll();
            yield return new WaitForSeconds(0.5f);   // 等上一发弹体结束
            MovePlayerAway(6f);
            yield return null;
            foreach (Projectile old in Object.FindObjectsOfType<Projectile>()) Object.Destroy(old.gameObject);
            yield return null;

            shooter = SelectWeapon(0);
            SetPrivateField(shooter, "_aimDir", Vector2.right);
            Vector2 aimPoint = new Vector2(14f, 0.6f);
            fireGun.Invoke(shooter, new object[] { bow, aimPoint });
            Projectile[] shots = Object.FindObjectsOfType<Projectile>();
            Assert.AreEqual(3, shots.Length, "满级弓箭每次射击应生成 3 支箭（主箭 + 2 支额外箭矢）");

            // 按角度排序：主箭在中间，两侧与主箭各差 ±30°（主箭自身带 ±1.5° 小散布）
            float[] angs = new float[3];
            for (int i = 0; i < 3; i++)
            {
                Vector2 v = (Vector2)velField.GetValue(shots[i]);
                angs[i] = Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg;
            }
            float[] sorted = (float[])angs.Clone();
            System.Array.Sort(sorted);
            Assert.LessOrEqual(Mathf.Abs(sorted[1]), bow.spreadDeg + 0.01f, "中间的主箭应沿瞄准方向（仅有自身 ±1.5° 散布）");
            Assert.AreEqual(-30f, sorted[0] - sorted[1], 0.02f, "下方额外箭矢与主箭成 −30°");
            Assert.AreEqual(30f, sorted[2] - sorted[1], 0.02f, "上方额外箭矢与主箭成 +30°");

            // 三支箭都无限穿透；主箭 100% 普通伤害，额外两支箭矢各 25% 普通伤害（v5.8）；不再有首目标 150%
            float expectBowDmg = bow.damage * meta.WeaponDamageMultiplier(0);   // 6 × 1.54 = 9.24
            float expectExtraDmg = expectBowDmg * WeaponDatabase.BowMaxPassiveExtraDamageMul;   // 9.24 × 0.25 = 2.31
            int mainIdx = System.Array.IndexOf(angs, sorted[1]);
            for (int i = 0; i < 3; i++)
            {
                Assert.IsTrue(shots[i].IsInfinitePierce, "满级被动下 3 支箭都应无限穿透");
                Assert.IsTrue(shots[i].IsBowHoming, "满级被动下 3 支箭都带索敌");
                Assert.AreEqual(i == mainIdx ? expectBowDmg : expectExtraDmg, shots[i].Damage, 0.01f,
                    i == mainIdx ? "主箭伤害 = 普通箭矢 100%（9.24）" : "额外箭矢伤害 = 普通箭矢 25%（2.31）");
            }
            foreach (Projectile sht in shots) Object.Destroy(sht.gameObject);
            yield return null;

            // ---- 3) 实战：主箭无限穿透 4 个目标，所有目标都按 100% 普通伤害结算（v5.8 移除首目标 150%）----
            Enemy.DestroyAll();
            yield return null;
            Enemy[] line = new Enemy[4];
            for (int i = 0; i < 4; i++)
            {
                line[i] = Enemy.Spawn(EnemyKind.Shooter, new Vector2(10.5f + i * 2.6f, 0f));
                line[i].Health.Init(500f);
                Rigidbody2D rb = line[i].GetComponent<Rigidbody2D>();
                rb.bodyType = RigidbodyType2D.Kinematic; rb.constraints = RigidbodyConstraints2D.FreezeAll;
                SetPrivateField(line[i], "_shootTimer", 999f);
            }
            yield return null;
            MovePlayerAway(6f);
            yield return null;
            SetPrivateField(shooter, "_aimDir", Vector2.right);
            fireGun.Invoke(shooter, new object[] { bow, aimPoint });
            // v5.7：3 支箭都带索敌；本测试只验证主箭穿透序列，停用两支额外箭矢避免它们拐弯进来干扰精确伤害断言
            Projectile[] shots3 = Object.FindObjectsOfType<Projectile>();
            Assert.AreEqual(3, shots3.Length, "满级弓箭每次射击应生成 3 支箭");
            Projectile mainArrow3 = null;
            float bestMidAng = 999f;
            for (int i = 0; i < shots3.Length; i++)
            {
                Vector2 v = (Vector2)velField.GetValue(shots3[i]);
                float a = Mathf.Abs(Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg);
                if (a < bestMidAng) { bestMidAng = a; mainArrow3 = shots3[i]; }
            }
            Assert.IsTrue(mainArrow3 != null && mainArrow3.IsInfinitePierce && mainArrow3.IsBowHoming, "应取到中间主箭");
            foreach (Projectile sp in shots3)
                if (sp != mainArrow3) { sp.gameObject.SetActive(false); Object.Destroy(sp.gameObject); }
            yield return new WaitForSeconds(0.8f);
            for (int i = 0; i < 4; i++)
                Assert.AreEqual(500f - expectBowDmg, line[i].Health.currentHp, 0.05f,
                    "第 " + (i + 1) + " 个被穿透的目标都按普通伤害 9.24 结算（v5.8：首个目标不再 150%，无限穿透不衰减）");
            foreach (Enemy e in line) Assert.IsTrue(e.IsAlive, "500 血的靶子不会被穿透箭击杀，确认箭矢穿过了全部 4 个目标");

            // ---- 4) 额外箭矢同样无限穿透（沿 +30° 路径排 3 个靶子）----
            Enemy.DestroyAll();
            foreach (Projectile old in Object.FindObjectsOfType<Projectile>()) Object.Destroy(old.gameObject);
            yield return null;
            MovePlayerAway(6f);
            yield return null;
            SetPrivateField(shooter, "_aimDir", Vector2.right);
            fireGun.Invoke(shooter, new object[] { bow, aimPoint });
            Projectile[] shots2 = Object.FindObjectsOfType<Projectile>();
            Assert.AreEqual(3, shots2.Length);
            Projectile upArrow = null;
            float upAng = -999f;
            for (int i = 0; i < shots2.Length; i++)
            {
                Vector2 v = (Vector2)velField.GetValue(shots2[i]);
                float a = Mathf.Atan2(v.y, v.x) * Mathf.Rad2Deg;
                if (a > upAng) { upAng = a; upArrow = shots2[i]; }
            }
            Assert.IsTrue(upArrow != null && upArrow.IsInfinitePierce && upArrow.IsBowHoming, "应能取到上方额外箭矢（同样无限穿透 + 索敌）");
            Vector2 uDir = new Vector2(Mathf.Cos(upAng * Mathf.Deg2Rad), Mathf.Sin(upAng * Mathf.Deg2Rad));
            // 只保留这支上斜箭（其余两支停用并销毁），沿它的初始方向排布靶子，索敌保持直飞
            foreach (Projectile sp in shots2)
                if (sp != upArrow) { sp.gameObject.SetActive(false); Object.Destroy(sp.gameObject); }
            yield return null;
            Vector2 uOrigin = upArrow.transform.position;
            Enemy[] trail = new Enemy[3];
            for (int i = 0; i < 3; i++)
            {
                Vector2 pt = uOrigin + uDir * (3.0f + i * 2.4f);
                trail[i] = SpawnFrozenFlyerAt(pt, 500f);
            }
            yield return new WaitForSeconds(0.9f);
            for (int i = 0; i < 3; i++)
                Assert.AreEqual(500f - expectExtraDmg, trail[i].Health.currentHp, 0.05f,
                    "额外箭矢也应无限穿透：第 " + (i + 1) + " 个目标吃 25% 普通伤害（9.24 × 0.25 = 2.31）");
        }


        /// <summary>测试辅助：在指定中心点放一只冻结（不移动 / 不开火）的飞行怪当靶子。</summary>
        private static Enemy SpawnFrozenFlyerAt(Vector2 center, float hp)
        {
            Enemy e = Enemy.Spawn(EnemyKind.Flyer, new Vector2(center.x, center.y - 0.39f));
            e.Health.Init(hp);
            Rigidbody2D rb = e.GetComponent<Rigidbody2D>();
            rb.bodyType = RigidbodyType2D.Kinematic;
            rb.constraints = RigidbodyConstraints2D.FreezeAll;
            rb.SetVelocity(Vector2.zero);
            e.transform.position = new Vector3(center.x, center.y, 0f);
            SetPrivateField(e, "_shootTimer", 999f);
            return e;
        }

        // ==================================================================
        // 122. v5.7 弓箭：取消装填时间限制（无限弹药、无需装填），弹药充足时发射间隔 0.50 秒
        //      —— 只受冷却限制：开火后 0.49 秒不能开火、0.50 秒可再次开火；弹匣不减少、永不进入装填
        // ==================================================================
        [Test]
        public void Bow_NoReload_InfiniteAmmo_FireInterval05()
        {
            WeaponDef bow = WeaponDatabase.ById("bow");
            Assert.AreEqual(0.50f, bow.fireInterval, 0.0001f, "v5.7：弓箭发射间隔改为 0.50 秒（原 0.15 秒）");
            Assert.IsTrue(bow.noReload, "v5.7：弓箭取消装填时间限制（无限弹药 / 无需装填）");
            Assert.AreEqual(0f, bow.reloadTime, 0.0001f, "弓箭不再有整匣装填时间");

            WeaponRuntime w = new WeaponRuntime(bow);
            Assert.IsTrue(w.NoReload, "运行时识别为无限弹药武器");
            Assert.AreEqual(w.MaxAmmo, w.Ammo, "开局满弹");
            Assert.IsTrue(w.TryFire(), "第一发可开火");
            Assert.AreEqual(w.MaxAmmo, w.Ammo, "无限弹药：开火不消耗弹匣");
            Assert.IsFalse(w.IsReloading, "开火后不进入装填");
            Assert.IsFalse(w.CanFire, "0.50 秒冷却中不能连发");
            Assert.IsFalse(w.TryFire(), "冷却中开火失败");
            w.Tick(0.49f);
            Assert.IsFalse(w.CanFire, "0.49 秒时冷却尚未结束（发射间隔 0.50 秒）");
            w.Tick(0.011f);
            Assert.IsTrue(w.CanFire, "0.50 秒后冷却结束可再次开火");
            Assert.IsTrue(w.TryFire());
            Assert.IsFalse(w.IsReloading, "连续开火也不会进入装填");

            // 连续打 40 发（超过旧弹匣 12 发）：始终不装填、弹匣始终满值，射速只受 0.50 秒间隔限制
            int shots = 2;
            for (int i = 0; i < 40; i++)
            {
                w.Tick(0.499f);
                Assert.IsFalse(w.CanFire, "0.499 秒时仍应冷却中（第 " + (i + 3) + " 发前）");
                w.Tick(0.002f);
                Assert.IsTrue(w.TryFire(), "冷却 0.50 秒后应可开火（第 " + (i + 3) + " 发）");
                Assert.AreEqual(w.MaxAmmo, w.Ammo, "无限弹药：弹匣始终满值");
                Assert.IsFalse(w.IsReloading, "不进入装填");
                shots++;
            }
            Assert.Greater(shots, bow.magSize * 3, "可连续射出远超旧弹匣 12 发的数量而无需装填");
            w.ForceReload();
            Assert.IsFalse(w.IsReloading, "手动装填（R）对无限弹药武器无效");

            // 基础对单持续 DPS = 6 / 0.50 = 12（旧版 6×12 / (11×0.15+0.62) ≈ 31.7）
            Assert.AreEqual(12f, SustainedDps(bow, bow.damage), 0.01f, "v5.7 弓箭基础持续 DPS = 6 / 0.50 = 12");
        }

        // ==================================================================
        // 123. v5.7 弓箭满级被动「索敌」：未命中过敌人的箭在屏幕内拐弯追踪；
        //      优先追踪离初始弹道最近（夹角最小）的敌人；与初始弹道夹角最多 90°，超出按 90° 方向直线飞出屏幕；
        //      已命中过敌人或飞出屏幕后的箭不再追踪
        // ==================================================================
        [UnityTest]
        public IEnumerator Bow_Homing_CurvesToNearestLineEnemy_Respects90Limit_AndStopsOffscreen()
        {
            yield return Boot();
            yield return StartCleanLevel(0);
            PlayerController p = PlayerController.Instance;
            MovePlayerAway(8f);
            yield return null;
            yield return null;
            CameraFollow.Instance.SnapToTarget();
            yield return null;
            Enemy.DestroyAll();
            yield return null;
            foreach (Projectile old in Object.FindObjectsOfType<Projectile>()) Object.Destroy(old.gameObject);
            yield return null;

            WeaponDef bow = WeaponDatabase.Guns[0];
            FieldInfo velField = typeof(Projectile).GetField("_velocity", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(velField, "应能读取弹体速度 _velocity");
            Assert.AreEqual(90f, Projectile.BowHomingMaxTurnDeg, 0.0001f, "索敌弹道与初始弹道最大夹角 90°");
            Assert.Greater(Projectile.BowHomingTurnRate, 0f, "索敌应有正向转向速度（弧线拐弯）");
            Camera cam = Camera.main;
            float halfW = cam.orthographicSize * Mathf.Max(0.1f, cam.aspect);
            float viewRight = cam.transform.position.x + halfW;

            System.Func<Vector2, Vector2, Projectile> LaunchHoming = (origin, dir) =>
                Projectile.Launch(bow, origin, dir, false, 1f,
                    false, false, null, 1f, 1f, false, false, false, false, 1f, false,
                    true, true);

            // ---- a) 初始弹道（水平向右）上无敌人、上方有敌人 → 箭矢拐弯向上命中（弧线索敌）----
            Vector2 o1 = new Vector2(8f, 1.6f);
            Enemy above = SpawnFrozenFlyerAt(new Vector2(13.5f, 3.4f), 500f);   // 与初始弹道夹角约 18° < 90°
            yield return null;
            Projectile a = LaunchHoming(o1, Vector2.right);
            Assert.IsTrue(a != null && a.IsBowHoming, "索敌箭应带索敌标记");
            float maxTurnZ = 0f;
            float t0 = Time.time;
            while (a != null && Time.time - t0 < 0.8f)
            {
                float z = a.transform.eulerAngles.z;
                if (z > 180f) z -= 360f;
                maxTurnZ = Mathf.Max(maxTurnZ, Mathf.Abs(z));
                p.Health.Heal(100f);
                yield return null;
            }
            Assert.Greater(maxTurnZ, 3f, "箭矢应拐弯（弹体朝向偏离初始弹道，实际最大 " + maxTurnZ.ToString("0.0") + "°）");
            Assert.LessOrEqual(maxTurnZ, 90.01f, "拐弯角度不应超过 90°");
            Assert.AreEqual(500f - bow.damage, above.Health.currentHp, 0.05f, "拐弯命中目标按普通 100% 伤害结算（6；v5.8 首目标不再 150%）");
            if (a != null) Object.Destroy(a.gameObject);

            // ---- b) 只有身后敌（夹角 > 90°）：按 90° 边界方向直线飞出屏幕，不命中身后敌人 ----
            Enemy.DestroyAll();
            yield return null;
            Vector2 o2 = new Vector2(8f, 1.6f);   // 靠左一些：留出转向所需屏幕空间，避免刚转到 90° 就出屏
            Enemy behind = SpawnFrozenFlyerAt(new Vector2(4f, 4.5f), 500f);   // 朝左上方 ≈ 144° > 90°
            yield return null;
            Projectile b = LaunchHoming(o2, Vector2.right);
            float maxZb = 0f;
            t0 = Time.time;
            while (b != null && Time.time - t0 < 1.2f)
            {
                float z = b.transform.eulerAngles.z;
                if (z > 180f) z -= 360f;
                maxZb = Mathf.Max(maxZb, z);
                yield return null;
            }
            Assert.Greater(maxZb, 80f, "超出 90° 的追踪需求应按 90° 弹道边界飞行（实际最大偏转 " + maxZb.ToString("0.0") + "°）");
            Assert.LessOrEqual(maxZb, 90.5f, "弹道偏转不应超过 90°");
            Assert.AreEqual(500f, behind.Health.currentHp, 0.05f, "超出 90° 弹道限制的身后敌人不会被追踪命中");
            Assert.IsTrue(b == null, "箭矢沿 90° 方向飞出屏幕后按寿命结束");

            // ---- c) 目标优先级：离初始弹道最近（夹角最小）的敌人优先，即使另一个更近 ----
            Enemy.DestroyAll();
            yield return null;
            Vector2 o3 = new Vector2(8f, 1.6f);
            Enemy nearLineFar = SpawnFrozenFlyerAt(new Vector2(13.5f, 3.2f), 500f);   // 夹角 ≈ 16°，距离 ≈ 5.7
            Enemy farLineClose = SpawnFrozenFlyerAt(new Vector2(9.8f, 4.2f), 500f);   // 夹角 ≈ 55°，距离 ≈ 3.2（更近但更偏）
            yield return null;
            Projectile c = LaunchHoming(o3, Vector2.right);
            yield return new WaitForSeconds(0.8f);
            Assert.AreEqual(500f - bow.damage, nearLineFar.Health.currentHp, 0.05f,
                "应优先追踪离初始弹道更近（夹角最小）的敌人，即使它更远（命中按普通 100% 伤害结算）");
            Assert.AreEqual(500f, farLineClose.Health.currentHp, 0.05f, "夹角更大的较近敌人不会被优先选中");
            if (c != null) Object.Destroy(c.gameObject);

            // ---- d) 飞出屏幕外的箭不能再追踪敌人（保持原方向直飞）----
            Enemy.DestroyAll();
            yield return null;
            Vector2 o4 = new Vector2(8f, 1.6f);
            Projectile d = LaunchHoming(o4, Vector2.right);
            float tWait = Time.time;
            while (d != null && d.transform.position.x < viewRight + 0.6f && Time.time - tWait < 0.95f) yield return null;
            Assert.IsTrue(d != null, "箭矢应在飞出屏幕前仍存活");
            Assert.IsTrue(d.IsBowHomingStopped, "飞出屏幕后应标记索敌停止");
            float yOff = d.transform.position.y;
            // 屏幕内放一个在箭矢斜上方（若还能追踪会拐弯）的敌人
            Enemy bait = SpawnFrozenFlyerAt(new Vector2(viewRight - 4f, yOff + 3f), 500f);
            yield return new WaitForSeconds(0.18f);
            Assert.IsTrue(d != null, "出屏后短时间内仍在飞");
            Assert.AreEqual(yOff, d.transform.position.y, 0.03f, "飞出屏幕后的箭不再拐弯追踪（保持水平直飞）");
            Assert.AreEqual(500f, bait.Health.currentHp, 0.05f, "飞出屏幕后的箭不会命中场上敌人");
            if (d != null) Object.Destroy(d.gameObject);

            // ---- e) 已命中过敌人的箭不再索敌（继续按当前方向直飞穿透）----
            Enemy.DestroyAll();
            yield return null;
            Vector2 o5 = new Vector2(8f, 1.6f);
            Enemy firstHit = SpawnFrozenFlyerAt(new Vector2(11f, 1.6f), 500f);      // 初始弹道上
            Enemy offLine = SpawnFrozenFlyerAt(new Vector2(14f, 4.6f), 500f);       // 命中后若继续索敌会拐上去打它
            yield return null;
            Projectile eArrow = LaunchHoming(o5, Vector2.right);
            yield return new WaitForSeconds(0.8f);
            Assert.AreEqual(500f - bow.damage, firstHit.Health.currentHp, 0.05f, "初始弹道上的目标吃普通 100% 伤害（6；v5.8 首目标不再 150%）");
            Assert.AreEqual(500f, offLine.Health.currentHp, 0.05f, "已命中过敌人后停止索敌，不会拐弯再打其他敌人");
        }

    }
}
