using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// <summary>
/// 自动存档运行时配置（默认值兜底；由 SaveLoadPanel 预制体上的 Inspector 字段推送覆盖）
/// </summary>
public class AutoSaveConfigData
{
    /// <summary>是否已从 SaveLoadPanel 预制体/实例应用过配置（避免重复加载）</summary>
    public bool LoadedFromPanel = false;
    public bool Enabled = true;
    public int EveryLines = 10;
    public bool OnChoice = true;
    public bool OnScriptSwitch = true;
}

/// <summary>
/// 存档管理器
/// </summary>
public class SaveManager : BaseManager<SaveManager>
{
    private const string SAVE_DATA_DIR = "SaveData";
    private const string SCREENSHOT_DIR = "Screenshots";
    private const int MAX_SAVE_SLOTS = 60;

    // 自动存档（独立于 60 个手动槽位之外的专用文件）
    private const string AUTO_SAVE_FILE = "save_auto.json";
    private const string AUTO_SCREENSHOT_FILE = "screenshot_auto.png";

    /// <summary>自动存档配置（运行时由 SaveLoadPanel 推送；面板未加载时使用默认值）</summary>
    public static readonly AutoSaveConfigData AutoSaveConfig = new AutoSaveConfigData();

    /// <summary>
    /// 截图缩略图最长边像素（保存时下采样；由 SaveLoadPanel.Inspector 推送，默认 480）。
    /// 全分辨率截图文件大、解码慢，是存档面板卡顿的主因。
    /// </summary>
    public static int ThumbnailMaxSize = 480;

    private Texture2D _tempScreenshot;
    public void Init()
    {
        // 创建存档目录
        string saveDir = Path.Combine(Application.persistentDataPath, SAVE_DATA_DIR);
        if (!Directory.Exists(saveDir))
        {
            Directory.CreateDirectory(saveDir);
        }
        
        // 创建截图目录
        string screenshotDir = Path.Combine(Application.persistentDataPath, SCREENSHOT_DIR);
        if (!Directory.Exists(screenshotDir))
        {
            Directory.CreateDirectory(screenshotDir);
        }
    }
    
    /// <summary>
    /// 保存游戏
    /// </summary>
    /// <param name="slotIndex">存档槽位</param>
    /// <param name="saveData">存档数据</param>
    public void SaveGame(int slotIndex, SaveData saveData)
    {
        if (slotIndex >= 0 && slotIndex < MAX_SAVE_SLOTS)
            TryCommit(slotIndex, saveData, false, out _);
    }

    public void SaveAutoGame(SaveData saveData) => TryCommit(-1, saveData, false, out _);

    internal bool TryCommit(int slot, SaveData data, bool thumbnail, out string error)
    {
        error = null;
        if (slot < -1 || slot >= MAX_SAVE_SLOTS || string.IsNullOrWhiteSpace(data?.ScriptFileName) ||
            string.IsNullOrWhiteSpace(data.LineID))
        {
            error = "存档槽、剧本或行 ID 无效。";
            return false;
        }

        string path = slot == -1 ? GetAutoSaveFilePath() : GetSaveFilePath(slot);
        string staged = null;
        try
        {
            if (thumbnail)
            {
                string candidate = ThumbnailPath(slot, data.SaveTick);
                while (File.Exists(candidate)) candidate = ThumbnailPath(slot, ++data.SaveTick);
                staged = WriteScreenshotThumbnail(candidate);
                data.ScreenshotPath = staged;
            }
            string json = LitJson.JsonMapper.ToJson(data);
            WriteAtomic(path, VNProjectConfig.Instance.UseAES ? AESUtil.Encrypt(json) : json);
        }
        catch (System.Exception e)
        {
            RemoveThumbnail(staged);
            error = "存档写入失败，原进度已保留。请检查存储空间、文件权限与加密配置。";
            Debug.LogError($"[SaveManager] {error} {e.Message}");
            return false;
        }

        // 仅清理引擎自己生成的文件名，绝不按外部存档提供的路径删除文件。
        if (data.SnapshotVersion > 0 && File.Exists(path + ".bak"))
        {
            var old = ReadSaveData(path + ".bak");
            if (old != null)
            {
                string obsolete = old.SnapshotVersion > 0 ? ThumbnailPath(slot, old.SaveTick) :
                    slot == -1 ? GetAutoScreenshotFilePath() : GetScreenshotFilePath(slot);
                if (obsolete != data.ScreenshotPath) RemoveThumbnail(obsolete);
            }
        }
        EventCenter.GetInstance().EventTrigger("GameSaved", slot);
        return true;
    }

    private static void WriteAtomic(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp = path + "." + System.Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, content);
            if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static string ThumbnailPath(int slot, long tick) =>
        Path.Combine(Application.persistentDataPath, SCREENSHOT_DIR, $"screenshot_{slot}_{tick}.png");

    private static void RemoveThumbnail(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { File.Delete(path); }
        catch (System.Exception e) { Debug.LogWarning($"[SaveManager] 无法移除旧缩略图：{e.Message}"); }
    }

    /// <summary>
    /// 加载游戏
    /// </summary>
    /// <param name="slotIndex">存档槽位</param>
    /// <returns>存档数据</returns>
    public SaveData LoadGame(int slotIndex)
    {
        if (slotIndex < 0 || slotIndex >= MAX_SAVE_SLOTS)
            return null;

        return ReadSlot(slotIndex, GetSaveFilePath(slotIndex));
    }

    /// <summary>
    /// 加载自动存档（独立文件）
    /// </summary>
    public SaveData LoadAutoGame()
    {
        return ReadSlot(-1, GetAutoSaveFilePath());
    }

    /// <summary>
    /// 按槽号和快照版本还原本机截图路径。
    /// </summary>
    private SaveData ReadSlot(int slot, string path)
    {
        var data = ReadSaveData(path);
        if (data != null && !string.IsNullOrEmpty(data.ScreenshotPath))
            data.ScreenshotPath = data.SnapshotVersion > 0 ? ThumbnailPath(slot, data.SaveTick) :
                slot == -1 ? GetAutoScreenshotFilePath() : GetScreenshotFilePath(slot);
        return data;
    }

    private static SaveData ParseSave(string json)
    {
        var data = LitJson.JsonMapper.ToObject<SaveData>(json);
        return string.IsNullOrWhiteSpace(data?.ScriptFileName) || string.IsNullOrWhiteSpace(data.LineID) ? null : data;
    }

    private SaveData ReadSaveData(string savePath)
    {
        if (!File.Exists(savePath)) return null;

        try
        {
            string content = File.ReadAllText(savePath);
            var config = VNProjectConfig.Instance;
            bool plain = content.TrimStart().StartsWith("{", System.StringComparison.Ordinal);
            if (plain && config.UseAES && !config.AllowLegacySaveImport)
            {
                Debug.LogWarning("[SaveManager] 加密模式已拒绝明文档。可在项目设置中显式启用旧档导入。");
                return null;
            }
            string json = plain ? content : AESUtil.Decrypt(content);
            if (string.IsNullOrEmpty(json))
            {
                Debug.LogWarning($"[SaveManager] {Path.GetFileName(savePath)} 无法通过验证，请检查密钥和旧档导入设置。");
                return null;
            }
            return ParseSave(json);
        }
        catch (System.Exception e)
        {
            Debug.LogError($"[SaveManager] 读取存档失败 {savePath}: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// 检查自动存档是否存在
    /// </summary>
    public bool IsAutoSaveExists()
    {
        return File.Exists(GetAutoSaveFilePath());
    }

    /// <summary>
    /// 删除自动存档（存档文件 + 截图）
    /// </summary>
    public void DeleteAutoSave()
    {
        string savedThumbnail = LoadAutoGame()?.ScreenshotPath;
        string savePath = GetAutoSaveFilePath();
        if (File.Exists(savePath))
        {
            File.Delete(savePath);
            RemoveThumbnail(savedThumbnail);
        }

        string screenshotPath = GetAutoScreenshotFilePath();
        if (File.Exists(screenshotPath))
        {
            File.Delete(screenshotPath);
        }

        EventCenter.GetInstance().EventTrigger("SaveDeleted", -1);
    }

    /// <summary>
    /// 应用自动存档配置（由 SaveLoadPanel 的 Inspector 字段推送）
    /// </summary>
    public static void ApplyAutoSaveConfig(bool enabled, int everyLines, bool onChoice, bool onScriptSwitch)
    {
        AutoSaveConfig.Enabled = enabled;
        AutoSaveConfig.EveryLines = Mathf.Max(1, everyLines);
        AutoSaveConfig.OnChoice = onChoice;
        AutoSaveConfig.OnScriptSwitch = onScriptSwitch;
        AutoSaveConfig.LoadedFromPanel = true;
    }
    
    /// <summary>
    /// 保存截图
    /// </summary>
    /// <param name="slotIndex">存档槽位</param>
    /// <param name="texture">截图纹理</param>
    /// <returns>截图路径</returns>
    public string SaveScreenshot(int slotIndex, Texture2D texture)
    {
        string screenshotPath = GetScreenshotFilePath(slotIndex);

        // 【新增】双保险：确保目录存在
        string dir = Path.GetDirectoryName(screenshotPath);
        if (!Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        // 【Fix-39】截图写盘异常（磁盘满/权限/占用）不得中断保存主流程：JSON 主数据可继续落盘。
        // 失败时仍返回原路径（文件不存在），避免返回 null 引发下游 File.Exists(null) 抛异常。
        try
        {
            byte[] bytes = texture.EncodeToPNG();
            File.WriteAllBytes(screenshotPath, bytes);
        }
        catch (System.Exception e)
        {
            Debug.LogError($"[SaveManager] 截图写入失败 {screenshotPath}: {e.Message}");
        }
        return screenshotPath;
    }
    
    /// <summary>
    /// 获取截图
    /// </summary>
    /// <param name="slotIndex">存档槽位</param>
    /// <returns>截图Texture2D</returns>
    public Texture2D GetScreenshot(int slotIndex)
    {
        string screenshotPath = LoadGame(slotIndex)?.ScreenshotPath ?? GetScreenshotFilePath(slotIndex);
        if (File.Exists(screenshotPath))
        {
            byte[] bytes = File.ReadAllBytes(screenshotPath);
            Texture2D texture = new Texture2D(2, 2);
            texture.LoadImage(bytes);
            return texture;
        }
        return null;
    }
    
    /// <summary>
    /// 检查存档是否存在
    /// </summary>
    /// <param name="slotIndex">存档槽位</param>
    /// <returns>是否存在</returns>
    public bool IsSaveExists(int slotIndex)
    {
        string savePath = GetSaveFilePath(slotIndex);
        return File.Exists(savePath);
    }
    
    /// <summary>
    /// 删除存档
    /// </summary>
    /// <param name="slotIndex">存档槽位</param>
    public void DeleteSave(int slotIndex)
    {
        if (slotIndex < 0 || slotIndex >= MAX_SAVE_SLOTS)
            return;
        
        // 删除存档文件
        string savedThumbnail = LoadGame(slotIndex)?.ScreenshotPath;
        string savePath = GetSaveFilePath(slotIndex);
        if (File.Exists(savePath))
        {
            File.Delete(savePath);
            RemoveThumbnail(savedThumbnail);
        }
        
        // 删除截图
        string screenshotPath = GetScreenshotFilePath(slotIndex);
        if (File.Exists(screenshotPath))
        {
            File.Delete(screenshotPath);
        }
        
        EventCenter.GetInstance().EventTrigger("SaveDeleted", slotIndex);
    }
    
    /// <summary>
    /// 自动档与手动档使用相同的可读性检查。
    /// </summary>
    public bool HasReadableSave()
    {
        if (LoadAutoGame() != null) return true;
        for (int slot = 0; slot < MAX_SAVE_SLOTS; slot++)
            if (LoadGame(slot) != null) return true;
        return false;
    }

    public List<SaveData> GetAllSaveData()
    {
        List<SaveData> saveDatas = new List<SaveData>();
        
        for (int i = 0; i < MAX_SAVE_SLOTS; i++)
        {
            SaveData saveData = LoadGame(i);
            if (saveData != null)
            {
                saveDatas.Add(saveData);
            }
        }
        
        return saveDatas;
    }
    
    /// <summary>
    /// 获取存档文件路径
    /// </summary>
    /// <param name="slotIndex">存档槽位</param>
    /// <returns>文件路径</returns>
    private string GetSaveFilePath(int slotIndex)
    {
        return Path.Combine(Application.persistentDataPath, SAVE_DATA_DIR, "save_" + slotIndex + ".json");
    }
    
    /// <summary>
    /// 获取截图文件路径
    /// </summary>
    /// <param name="slotIndex">存档槽位</param>
    /// <returns>文件路径</returns>
    private string GetScreenshotFilePath(int slotIndex)
    {
        return Path.Combine(Application.persistentDataPath, SCREENSHOT_DIR, "screenshot_" + slotIndex + ".png");
    }

    /// <summary>
    /// 获取自动存档文件路径
    /// </summary>
    private string GetAutoSaveFilePath()
    {
        return Path.Combine(Application.persistentDataPath, SAVE_DATA_DIR, AUTO_SAVE_FILE);
    }

    /// <summary>
    /// 获取自动存档截图路径
    /// </summary>
    private string GetAutoScreenshotFilePath()
    {
        return Path.Combine(Application.persistentDataPath, SCREENSHOT_DIR, AUTO_SCREENSHOT_FILE);
    }
    
    /// <summary>
    /// 获取最大存档槽位数
    /// </summary>
    /// <returns>最大存档槽位数</returns>
    public int GetMaxSaveSlots()
    {
        return MAX_SAVE_SLOTS;
    }

    public void CaptureCurrentScreen()
    {
        if (_tempScreenshot != null) Object.Destroy(_tempScreenshot);

        _tempScreenshot = null;
        try
        {
            var cam = VNovelizer.Core.Theater.SceneCameraManager.GetInstance().Camera;
            if (cam == null || !cam.isActiveAndEnabled)
            {
                _tempScreenshot = ScreenCapture.CaptureScreenshotAsTexture();
                return;
            }
            int w = Screen.width, h = Screen.height;
            var previous = RenderTexture.active;
            var target = cam.targetTexture;
            var rt = RenderTexture.GetTemporary(w, h, 24);
            try
            {
                cam.targetTexture = rt;
                cam.Render();
                RenderTexture.active = rt;
                _tempScreenshot = new Texture2D(w, h, TextureFormat.RGB24, false);
                _tempScreenshot.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                _tempScreenshot.Apply();
            }
            finally
            {
                cam.targetTexture = target;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
            }
        }
        catch (System.Exception e)
        {
            if (_tempScreenshot != null) Object.Destroy(_tempScreenshot);
            _tempScreenshot = null;
            Debug.LogWarning($"[SaveManager] 截图失败，继续保存进度：{e.Message}");
        }
    }

    public string SaveCachedScreenshot(int slotIndex)
    {
        return WriteScreenshotThumbnail(GetScreenshotFilePath(slotIndex));
    }

    /// <summary>
    /// 将缓存截图写入自动存档专用截图文件
    /// </summary>
    public string SaveCachedAutoScreenshot()
    {
        return WriteScreenshotThumbnail(GetAutoScreenshotFilePath());
    }

    /// <summary>
    /// 将缓存截图下采样为缩略图后写入文件：
    /// 全分辨率 PNG（如 1920×1080，单张数 MB）会显著拖慢存档面板的批量加载，
    /// 缩略图（默认最长边 480px，几十 KB）可实现近乎瞬时的槽位预览。
    /// </summary>
    private string WriteScreenshotThumbnail(string screenshotPath)
    {
        Texture2D thumb = null;
        try
        {
            if (_tempScreenshot == null) CaptureCurrentScreen();
            if (_tempScreenshot == null) return null;
            Directory.CreateDirectory(Path.GetDirectoryName(screenshotPath));
            thumb = CreateThumbnail(_tempScreenshot, ThumbnailMaxSize);
            byte[] png = (thumb != null ? thumb : _tempScreenshot).EncodeToPNG();
            File.WriteAllBytes(screenshotPath, png);
            return screenshotPath;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning($"[SaveManager] 缩略图失败，继续保存进度：{e.Message}");
            return null;
        }
        finally { if (thumb != null) Object.Destroy(thumb); }
    }

    public static Texture2D CreateThumbnail(Texture2D source, int maxSize)
    {
        if (source == null || maxSize <= 0 || source.width <= 0 || source.height <= 0)
            return null;

        float scale = Mathf.Min((float)maxSize / source.width, (float)maxSize / source.height);
        if (scale >= 1f) return null; // 源图已足够小

        int w = Mathf.Max(2, Mathf.RoundToInt(source.width * scale));
        int h = Mathf.Max(2, Mathf.RoundToInt(source.height * scale));

        RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        RenderTexture prev = RenderTexture.active;
        Texture2D thumb = null;
        try
        {
            Graphics.Blit(source, rt);
            RenderTexture.active = rt;
            thumb = new Texture2D(w, h, TextureFormat.RGB24, false);
            thumb.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            thumb.Apply(false, false);
            return thumb;
        }
        catch
        {
            if (thumb != null) Object.Destroy(thumb);
            throw;
        }
        finally
        {
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
        }
    }
}