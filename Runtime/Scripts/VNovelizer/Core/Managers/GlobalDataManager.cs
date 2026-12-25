using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.IO;

/// <summary>
/// 全局数据管理器（管理不随存档槽位变化的数据）
/// </summary>
public class GlobalDataManager : BaseManager<GlobalDataManager>
{
    private GlobalData globalData;
    private HashSet<string> readLines = new HashSet<string>(StringComparer.Ordinal);
    private HashSet<string> legacyLines = new HashSet<string>(StringComparer.Ordinal);
    private bool pendingWrite;
    private float flushAt, flushDeadline;
    private MonoController writeController;

    private void QueueWrite()
    {
        float now = Time.realtimeSinceStartup;
        if (!pendingWrite)
        {
            pendingWrite = true;
            flushDeadline = now + 2f;
        }
        flushAt = Mathf.Min(now + .35f, flushDeadline);
        if (!Application.isPlaying || writeController != null) return;
        var mono = MonoManager.GetInstance();
        mono.AddUpdateListener(CheckWrite);
        writeController = mono.controller;
        writeController.Suspending += FlushPending;
    }

    private void CheckWrite()
    {
        if (pendingWrite && Time.realtimeSinceStartup >= flushAt) FlushPending();
    }

    public void FlushPending()
    {
        if (pendingWrite) SaveGlobalData();
    }

    private void ClearWriteSchedule()
    {
        pendingWrite = false;
        if (writeController == null) return;
        writeController.RemoveUpdateListener(CheckWrite);
        writeController.Suspending -= FlushPending;
        writeController = null;
    }

    private const string GLOBAL_DATA_PATH = "global_data.json";
    private bool isInitialized = false;
    
    /// <summary>
    /// 初始化
    /// </summary>
    public void Init()
    {
        if (isInitialized) return;
        
        LoadGlobalData();
        ApplyDisplaySettings();
        ApplyAudioSettings();
        ApplyTextSettings();
        isInitialized = true;
    }

    /// <summary>
    /// 重新加载并应用所有设置（用于跨 Play Mode 或外部修改后强制刷新）
    /// </summary>
    public void ReloadAndApplySettings()
    {
        FlushPending();
        if (pendingWrite) return;
        LoadGlobalData();
        ApplyDisplaySettings();
        ApplyAudioSettings();
        ApplyTextSettings();
        isInitialized = true;
    }

    /// <summary>
    /// 应用所有设置到各 Manager（音量 + 文本 + 显示）
    /// 可在外部调用以强制刷新设置
    /// </summary>
    public void ApplyAllSettings()
    {
        EnsureInitialized();
        ApplyDisplaySettings();
        ApplyAudioSettings();
        ApplyTextSettings();
    }
    
    /// <summary>
    /// 确保已初始化（懒加载）
    /// </summary>
    private void EnsureInitialized()
    {
        if (!isInitialized)
        {
            Init();
        }
    }
    
    /// <summary>
    /// 应用显示设置（分辨率、全屏模式）
    /// </summary>
    private void ApplyDisplaySettings()
    {
        if (globalData != null)
        {
            Screen.SetResolution(globalData.ScreenWidth, globalData.ScreenHeight, globalData.IsFullScreen);
        }
    }
    
    /// <summary>
    /// 应用音频设置到各 Manager（Master/BGM/Voice/SFX）
    /// 在 Init 时调用，确保磁盘保存的音量设置被正确同步到运行时
    /// </summary>
    private void ApplyAudioSettings()
    {
        if (globalData == null) return;
        
        // Master Volume → AudioListener
        AudioListener.volume = globalData.MasterVolume;
        
        // BGM Volume → MusicManager
        MusicManager.GetInstance().ChangeBGMVolume(globalData.BGMVolume);
        
        // Voice Volume → VoiceManager
        VoiceManager.GetInstance().ChangeVoiceVolume(globalData.VoiceVolume);
        
        // SFX Volume → MusicManager
        MusicManager.GetInstance().ChangeSFXVolume(globalData.SFXVolume);
    }
    
    /// <summary>
    /// 应用文本设置（触发事件通知 VNGameplayPanel 等）
    /// 在 Init 时调用，确保文本速度和自动播放速度被正确同步
    /// </summary>
    private void ApplyTextSettings()
    {
        if (globalData == null) return;
        
        // 触发无参事件，通知 VNGameplayPanel 读取最新的 TextSpeed / AutoSpeed
        EventCenter.GetInstance().EventTrigger("TextSpeedChanged");
        EventCenter.GetInstance().EventTrigger("AutoSpeedChanged");
    }
    
    /// <summary>
    /// 加载全局数据
    /// </summary>
    private void LoadGlobalData()
    {
        string path = Application.persistentDataPath + "/" + GLOBAL_DATA_PATH;
        if (File.Exists(path))
        {
            // 【Fix-37】global_data.json 损坏/被占用时绝不能让异常沿 Init() 上抛导致游戏无法启动：
            // 备份坏文件并重建默认值（与 SaveManager.ReadSaveData 的容错保持一致）。
            try
            {
                string json = File.ReadAllText(path);
                globalData = LitJson.JsonMapper.ToObject<GlobalData>(json) ?? new GlobalData();
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[GlobalDataManager] 全局数据损坏，备份并重建默认值: {e.Message}");
                try { File.Move(path, path + ".corrupted_" + DateTime.Now.Ticks); } catch { }
                globalData = new GlobalData();
            }
        }
        else
        {
            // 创建默认全局数据
            globalData = new GlobalData();
            // 使用当前屏幕分辨率作为默认值
            globalData.ScreenWidth = Screen.currentResolution.width;
            globalData.ScreenHeight = Screen.currentResolution.height;
            globalData.IsFullScreen = Screen.fullScreen;
            SaveGlobalData();
        }
        
        // 确保分辨率数据有效
        if (globalData.ScreenWidth <= 0 || globalData.ScreenHeight <= 0)
        {
            globalData.ScreenWidth = Screen.currentResolution.width;
            globalData.ScreenHeight = Screen.currentResolution.height;
            SaveGlobalData();
        }
        
        // 确保新添加的字典已初始化（兼容旧版本数据）
        globalData.ReadLineIDs ??= new List<string>();
        globalData.ReadScriptLines ??= new List<string>();
        legacyLines = new HashSet<string>(globalData.ReadLineIDs, StringComparer.Ordinal);
        readLines = new HashSet<string>(globalData.ReadScriptLines, StringComparer.Ordinal);

        if (globalData.IntFlags == null)
        {
            globalData.IntFlags = new Dictionary<string, int>();
        }
        if (globalData.StringFlags == null)
        {
            globalData.StringFlags = new Dictionary<string, string>();
        }
        if (globalData.FloatFlags == null)
        {
            globalData.FloatFlags = new Dictionary<string, float>();
        }
        
        // 确保新添加的列表已初始化（兼容旧版本数据）
        if (globalData.UnlockedScenes == null)
        {
            globalData.UnlockedScenes = new List<string>();
        }
        if (globalData.UnlockedMusic == null)
        {
            globalData.UnlockedMusic = new List<string>();
        }
    }
    
    /// <summary>
    /// 保存全局数据
    /// </summary>
    private void SaveGlobalData()
    {
        // 【Fix-36】原子写入：先写临时文件再替换，避免写一半崩溃损坏全局数据（损坏即启动崩溃，见 LoadGlobalData）。
        string path = Application.persistentDataPath + "/" + GLOBAL_DATA_PATH;
        try
        {
            string json = LitJson.JsonMapper.ToJson(globalData);
            string tmpPath = path + ".tmp";
            File.WriteAllText(tmpPath, json);
            if (File.Exists(path)) File.Replace(tmpPath, path, path + ".bak");
            else File.Move(tmpPath, path);
            ClearWriteSchedule();
        }
        catch (System.Exception e)
        {
            if (pendingWrite) flushAt = flushDeadline = Time.realtimeSinceStartup + 2f;
            Debug.LogError($"[GlobalDataManager] 全局数据写入失败: {e.Message}");
        }
    }
    
    /// <summary>
    /// 获取全局数据（自动初始化）
    /// </summary>
    /// <returns>全局数据</returns>
    public GlobalData GetGlobalData()
    {
        EnsureInitialized();
        return globalData;
    }
    
    /// <summary>
    /// 解锁CG
    /// </summary>
    /// <param name="cgName">CG名称</param>
    public void UnlockCG(string cgName)
    {
        EnsureInitialized();
        if (!globalData.UnlockedCGs.Contains(cgName))
        {
            globalData.UnlockedCGs.Add(cgName);
            SaveGlobalData();
            EventCenter.GetInstance().EventTrigger("CGUnlocked", cgName);
        }
    }
    
    /// <summary>
    /// 检查CG是否已解锁
    /// </summary>
    /// <param name="cgName">CG名称</param>
    /// <returns>是否已解锁</returns>
    public bool IsCGUnlocked(string cgName)
    {
        EnsureInitialized();
        return globalData.UnlockedCGs.Contains(cgName);
    }
    
    /// <summary>
    /// 解锁音乐
    /// </summary>
    /// <param name="musicName">音乐名称</param>
    public void UnlockMusic(string musicName)
    {
        EnsureInitialized();
        if (!globalData.UnlockedMusic.Contains(musicName))
        {
            globalData.UnlockedMusic.Add(musicName);
            SaveGlobalData();
            EventCenter.GetInstance().EventTrigger("MusicUnlocked", musicName);
        }
    }
    
    /// <summary>
    /// 检查音乐是否已解锁
    /// </summary>
    /// <param name="musicName">音乐名称</param>
    /// <returns>是否已解锁</returns>
    public bool IsMusicUnlocked(string musicName)
    {
        EnsureInitialized();
        return globalData.UnlockedMusic.Contains(musicName);
    }
    
    /// <summary>
    /// 解锁场景
    /// </summary>
    /// <param name="sceneID">场景ID</param>
    public void UnlockScene(string sceneID)
    {
        EnsureInitialized();
        if (!globalData.UnlockedScenes.Contains(sceneID))
        {
            globalData.UnlockedScenes.Add(sceneID);
            SaveGlobalData();
            EventCenter.GetInstance().EventTrigger("SceneUnlocked", sceneID);
        }
    }
    
    /// <summary>
    /// 检查场景是否已解锁
    /// </summary>
    /// <param name="sceneID">场景ID</param>
    /// <returns>是否已解锁</returns>
    public bool IsSceneUnlocked(string sceneID)
    {
        EnsureInitialized();
        return globalData.UnlockedScenes.Contains(sceneID);
    }
    
    /// <summary>
    /// 添加已读剧情ID
    /// </summary>
    /// <param name="lineID">剧情行ID</param>
    public void AddReadLineID(string lineID)
    {
        EnsureInitialized();
        if (string.IsNullOrEmpty(lineID) || !legacyLines.Add(lineID)) return;
        globalData.ReadLineIDs.Add(lineID);
        QueueWrite();
    }

    private static string ReadKey(string script, string line) => script.Length + ":" + script + line;

    public void AddReadLineID(string script, string lineID)
    {
        if (string.IsNullOrEmpty(script)) { AddReadLineID(lineID); return; }
        if (string.IsNullOrEmpty(lineID)) return;
        EnsureInitialized();
        var key = ReadKey(script, lineID);
        if (!readLines.Add(key)) return;
        globalData.ReadScriptLines.Add(key);
        QueueWrite();
    }

    public bool IsLineRead(string script, string lineID)
    {
        if (string.IsNullOrEmpty(script)) return IsLineRead(lineID);
        EnsureInitialized();
        return !string.IsNullOrEmpty(lineID) && readLines.Contains(ReadKey(script, lineID));
    }
    
    /// <summary>
    /// 检查剧情是否已读
    /// </summary>
    /// <param name="lineID">剧情行ID</param>
    /// <returns>是否已读</returns>
    public bool IsLineRead(string lineID)
    {
        EnsureInitialized();
        return legacyLines.Contains(lineID);
    }
    
    /// <summary>
    /// 更新音量设置
    /// </summary>
    /// <param name="masterVolume">主音量</param>
    /// <param name="bgmVolume">BGM音量</param>
    /// <param name="voiceVolume">语音音量</param>
    /// <param name="sfxVolume">音效音量</param>
    public void UpdateVolumeSettings(float masterVolume, float bgmVolume, float voiceVolume, float sfxVolume)
    {
        EnsureInitialized();
        globalData.MasterVolume = masterVolume;
        globalData.BGMVolume = bgmVolume;
        globalData.VoiceVolume = voiceVolume;
        globalData.SFXVolume = sfxVolume;
        
        // 更新系统音量
        AudioListener.volume = masterVolume;
        MusicManager.GetInstance().ChangeBGMVolume(bgmVolume);
        VoiceManager.GetInstance().ChangeVoiceVolume(voiceVolume);
        MusicManager.GetInstance().ChangeSFXVolume(sfxVolume);
        
        QueueWrite();
    }
    
    /// <summary>
    /// 更新文本速度
    /// </summary>
    /// <param name="textSpeed">文本速度</param>
    public void UpdateTextSpeed(float textSpeed)
    {
        EnsureInitialized();
        globalData.TextSpeed = textSpeed;
        QueueWrite();
        // 触发无参事件（VNGameplayPanel 注册的是无参回调，带参版会因 EventInfo 类型不匹配而失效）
        EventCenter.GetInstance().EventTrigger("TextSpeedChanged");
    }
    
    /// <summary>
    /// 更新自动播放速度
    /// </summary>
    /// <param name="autoSpeed">自动播放速度</param>
    public void UpdateAutoSpeed(float autoSpeed)
    {
        EnsureInitialized();
        globalData.AutoSpeed = autoSpeed;
        QueueWrite();
        // 触发无参事件，通知 VNGameplayPanel 读取最新的 AutoSpeed
        EventCenter.GetInstance().EventTrigger("AutoSpeedChanged");
    }
    
    /// <summary>
    /// 更新显示模式
    /// </summary>
    /// <param name="isFullScreen">是否全屏</param>
    public void UpdateDisplayMode(bool isFullScreen)
    {
        EnsureInitialized();
        globalData.IsFullScreen = isFullScreen;
        Screen.fullScreen = isFullScreen;
        SaveGlobalData();
    }

    /// <summary>
    /// 【UI 本地化开箱即送】持久化用户选择的语言（locale 代码）。
    /// 实际切换由 SettingsPanel 调用 LocalizationSettings.SelectedLocale 完成，
    /// 这里只负责记住选择（下次启动恢复）。
    /// </summary>
    public void UpdateLanguage(string languageCode)
    {
        EnsureInitialized();
        if (globalData == null)
            return;
        globalData.LanguageCode = languageCode ?? "";
        SaveGlobalData();
    }
    
    /// <summary>
    /// 更新分辨率
    /// </summary>
    /// <param name="width">宽度</param>
    /// <param name="height">高度</param>
    /// <param name="isFullScreen">是否全屏</param>
    public void UpdateResolution(int width, int height, bool isFullScreen)
    {
        EnsureInitialized();
        globalData.ScreenWidth = width;
        globalData.ScreenHeight = height;
        globalData.IsFullScreen = isFullScreen;
        Screen.SetResolution(width, height, isFullScreen);
        SaveGlobalData();
    }

    public void AddHistoryLog(string speaker, string text, string voiceID)
    {
        EnsureInitialized();
        if (globalData == null) return;

        // 创建新条目
        HistoryEntry entry = new HistoryEntry(speaker, text, voiceID);
        globalData.HistoryLog.Add(entry);

        // 限制上限 (比如100条)
        if (globalData.HistoryLog.Count > 100)
        {
            globalData.HistoryLog.RemoveAt(0);
        }
    }

    public List<HistoryEntry> GetHistoryLog()
    {
        EnsureInitialized();
        return globalData != null ? globalData.HistoryLog : new List<HistoryEntry>();
    }
    
    /// <summary>
    /// 清空历史记录
    /// </summary>
    public void ClearHistoryLog()
    {
        EnsureInitialized();
        if (globalData != null)
        {
            globalData.HistoryLog.Clear();
            SaveGlobalData();
            Debug.Log("[GlobalDataManager] 历史记录已清空");
        }
    }
    
    /// <summary>
    /// 恢复历史记录（从存档加载）
    /// </summary>
    public void RestoreHistoryLog(List<HistoryEntry> historyLog)
    {
        EnsureInitialized();
        if (globalData != null && historyLog != null)
        {
            globalData.HistoryLog = new List<HistoryEntry>(historyLog);
            SaveGlobalData();
            Debug.Log($"[GlobalDataManager] 已恢复 {historyLog.Count} 条历史记录");
        }
    }
    
    /// <summary>
    /// 设置游戏标志（bool类型）
    /// </summary>
    /// <param name="flagName">标志名称</param>
    /// <param name="value">标志值</param>
    public void SetBoolFlag(string flagName, bool value)
    {
        EnsureInitialized();
        if (globalData != null)
        {
            globalData.SetFlag(flagName, value);
            SaveGlobalData();
        }
    }
    
    /// <summary>
    /// 获取游戏标志（bool类型）
    /// </summary>
    /// <param name="flagName">标志名称</param>
    /// <returns>标志值，如果不存在则返回false</returns>
    public bool GetBoolFlag(string flagName)
    {
        EnsureInitialized();
        return globalData != null ? globalData.GetFlag(flagName) : false;
    }
    
    /// <summary>
    /// 设置游戏标志（int类型）
    /// </summary>
    /// <param name="flagName">标志名称</param>
    /// <param name="value">标志值</param>
    public void SetIntFlag(string flagName, int value)
    {
        EnsureInitialized();
        if (globalData != null)
        {
            globalData.SetIntFlag(flagName, value);
            SaveGlobalData();
        }
    }
    
    /// <summary>
    /// 获取游戏标志（int类型）
    /// </summary>
    /// <param name="flagName">标志名称</param>
    /// <returns>标志值，如果不存在则返回0</returns>
    public int GetIntFlag(string flagName)
    {
        EnsureInitialized();
        return globalData != null ? globalData.GetIntFlag(flagName) : 0;
    }
    
    /// <summary>
    /// 设置游戏标志（string类型）
    /// </summary>
    /// <param name="flagName">标志名称</param>
    /// <param name="value">标志值</param>
    public void SetStringFlag(string flagName, string value)
    {
        EnsureInitialized();
        if (globalData != null)
        {
            globalData.SetStringFlag(flagName, value);
            SaveGlobalData();
        }
    }
    
    /// <summary>
    /// 获取游戏标志（string类型）
    /// </summary>
    /// <param name="flagName">标志名称</param>
    /// <returns>标志值，如果不存在则返回空字符串</returns>
    public string GetStringFlag(string flagName)
    {
        EnsureInitialized();
        return globalData != null ? globalData.GetStringFlag(flagName) : "";
    }

    /// <summary>
    /// 设置游戏标志（float类型）
    /// </summary>
    public void SetFloatFlag(string flagName, float value)
    {
        EnsureInitialized();
        if (globalData != null)
        {
            globalData.SetFloatFlag(flagName, value);
            SaveGlobalData();
        }
    }

    /// <summary>
    /// 获取游戏标志（float类型）
    /// </summary>
    /// <returns>标志值，如果不存在则返回 0</returns>
    public float GetFloatFlag(string flagName)
    {
        EnsureInitialized();
        return globalData != null ? globalData.GetFloatFlag(flagName) : 0f;
    }
}