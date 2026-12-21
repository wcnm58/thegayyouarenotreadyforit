using UnityEngine;

namespace EmberCorridor
{
    /// <summary>
    /// 存档读写：PlayerPrefs + JsonUtility。带异常保护，存档损坏时回退到全新进度。
    /// </summary>
    public static class SaveSystem
    {
        public const string SaveKey = "yhlh_save_v1";

        public static MetaProgress Load()
        {
            try
            {
                if (PlayerPrefs.HasKey(SaveKey))
                {
                    string json = PlayerPrefs.GetString(SaveKey, "");
                    if (!string.IsNullOrEmpty(json))
                    {
                        MetaProgress m = JsonUtility.FromJson<MetaProgress>(json);
                        if (m != null)
                        {
                            m.Normalize();
                            return m;
                        }
                    }
                }
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[SaveSystem] 读取存档失败，已重置为全新进度：" + e.Message);
            }
            return new MetaProgress();
        }

        public static void Save(MetaProgress meta)
        {
            if (meta == null) return;
            try
            {
                PlayerPrefs.SetString(SaveKey, JsonUtility.ToJson(meta));
                PlayerPrefs.Save();
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[SaveSystem] 写入存档失败：" + e.Message);
            }
        }

        public static void Delete()
        {
            try
            {
                PlayerPrefs.DeleteKey(SaveKey);
                PlayerPrefs.Save();
            }
            catch (System.Exception)
            {
                // 忽略
            }
        }
    }
}
