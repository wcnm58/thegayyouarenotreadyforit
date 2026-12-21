using System.Collections.Generic;
using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 掉落物：强化石（金色小方块）或符石（按稀有度着色：白 / 绿 / 蓝 / 紫 / 橙）。
    /// 纯逻辑实现（距离吸附 + 拾取），不需要碰撞体。
    /// 进入玩家 3.2 格范围会被吸过去，0.65 格内自动拾取。
    /// </summary>
    public class Pickup : MonoBehaviour
    {
        public enum PickupKind
        {
            Material,
            Rune,
            WeaponShard,
            SpellShard
        }

        public PickupKind Kind { get; private set; }
        public RuneStone Stone { get; private set; }
        public int Amount { get; private set; }

        private const float MagnetRadius = 3.2f;
        private const float CollectRadius = 0.65f;

        private static readonly List<Pickup> Active = new List<Pickup>();
        private float _age;
        private bool _collected;

        private void OnEnable()
        {
            if (!Active.Contains(this)) Active.Add(this);
        }

        private void OnDisable()
        {
            Active.Remove(this);
        }

        /// <summary>通关瞬间把场上所有掉落物自动收进背包（Boss 掉落 / 漏捡的材料不会被结算吞掉）。</summary>
        public static void CollectAll()
        {
            if (Active.Count == 0) return;
            Pickup[] snapshot = Active.ToArray();
            for (int i = 0; i < snapshot.Length; i++)
            {
                if (snapshot[i] != null) snapshot[i].Collect();
            }
        }

        private static readonly Color MaterialColor = new Color(0.94f, 0.77f, 0.54f, 1f);
        private static readonly Color WeaponShardColor = new Color(0.95f, 0.52f, 0.34f, 1f);
        private static readonly Color SpellShardColor = new Color(0.42f, 0.74f, 0.98f, 1f);

        public static Pickup SpawnMaterial(Vector2 pos, int amount = 1)
        {
            return Create(PickupKind.Material, pos, amount, null);
        }

        /// <summary>掉落武器碎片（解锁 / 升级武器用）。</summary>
        public static Pickup SpawnWeaponShard(Vector2 pos, int amount = 1)
        {
            return Create(PickupKind.WeaponShard, pos, amount, null);
        }

        /// <summary>掉落地方法术碎片（解锁 / 升级法术用）。</summary>
        public static Pickup SpawnSpellShard(Vector2 pos, int amount = 1)
        {
            return Create(PickupKind.SpellShard, pos, amount, null);
        }

        /// <summary>掉落一颗符石（按稀有度着色）。</summary>
        public static Pickup SpawnStone(Vector2 pos, RuneStone stone)
        {
            return Create(PickupKind.Rune, pos, 1, stone);
        }

        private static Pickup Create(PickupKind kind, Vector2 pos, int amount, RuneStone stone)
        {
            string goName;
            if (kind == PickupKind.Material) goName = "Pickup_Material";
            else if (kind == PickupKind.WeaponShard) goName = "Pickup_WeaponShard";
            else if (kind == PickupKind.SpellShard) goName = "Pickup_SpellShard";
            else goName = "Pickup_Stone_" + (stone != null ? stone.id : "?");
            GameObject go = new GameObject(goName);

            // 稍微散开一点，避免多个掉落物叠在同一个点
            Vector2 p = pos + new Vector2(Random.Range(-0.3f, 0.3f), Random.Range(0.1f, 0.45f));
            go.transform.position = new Vector3(p.x, p.y, 0f);
            if (LevelManager.Instance != null && LevelManager.Instance.RuntimeRoot != null)
                go.transform.SetParent(LevelManager.Instance.RuntimeRoot, true);

            int rarity = stone != null ? stone.RarityIndex : 0;
            Color color;
            if (kind == PickupKind.Material) color = MaterialColor;
            else if (kind == PickupKind.WeaponShard) color = WeaponShardColor;
            else if (kind == PickupKind.SpellShard) color = SpellShardColor;
            else color = RuneUtil.LightColor(rarity);
            float size = kind == PickupKind.Material ? 0.24f : (kind == PickupKind.Rune ? 0.30f : 0.26f);
            SpriteFactory.AddSquare(go, color, 4, size, size);
            // 外圈柔光：让掉落在暗色地面上更醒目
            SpriteFactory.CreateVisual(go.transform, "Glow", Vector3.zero, size * 2.1f, size * 2.1f,
                new Color(color.r, color.g, color.b, 0.16f), 3);

            Pickup pk = go.AddComponent<Pickup>();
            pk.Kind = kind;
            pk.Amount = amount;
            pk.Stone = stone;
            return pk;
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            _age += dt;

            // 轻微旋转，让掉落物显眼
            transform.rotation = Quaternion.Euler(0f, 0f, _age * 150f);

            PlayerController player = PlayerController.Instance;
            if (player == null || (player.Health != null && player.Health.IsDead)) return;

            Vector2 to = (Vector2)player.transform.position - (Vector2)transform.position;
            float d = to.magnitude;

            if (d < MagnetRadius && d > 0.001f)
            {
                float pull = Mathf.Lerp(3f, 14f, 1f - d / MagnetRadius);
                transform.position += (Vector3)(to / d * (pull * dt));
            }

            if (d < CollectRadius) Collect();
        }

        private void Collect()
        {
            if (_collected) return;
            _collected = true;
            Active.Remove(this);
            GameManager gm = GameManager.Instance;
            if (gm != null)
            {
                if (Kind == PickupKind.Material) gm.AddMaterials(Amount);
                else if (Kind == PickupKind.WeaponShard) gm.AddWeaponShards(Amount);
                else if (Kind == PickupKind.SpellShard) gm.AddSpellShards(Amount);
                else gm.AddRuneStone(Stone);
            }
            Destroy(gameObject);
        }
    }
}
