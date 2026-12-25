using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// MVP - Presenter：角色编辑器的业务逻辑层。
/// 负责角色数据的加载、筛选、CRUD 操作。
/// </summary>
public class CharacterEditorPresenter
{
    /// <summary>角色资产目录：工作区（新项目）或旧版 Resources 目录（存量项目），见 VNProjectPaths</summary>
    private static string CHARACTER_PATH => VNProjectPaths.CharactersFolder;

    /// <summary>
    /// 注册角色资产进 Addressables（键 = 角色类别前缀/角色ID）。
    /// 运行时 CharacterResManager 按 CharacterResPath 的类别 Label 批量检索——Label 由注册写入。
    /// 未初始化 Addressables 的项目（旧版兼容模式）自动跳过。
    /// </summary>
    private static void RegisterCharacterAddress(string assetPath, string characterId)
    {
        string category = VNProjectConfig.Instance != null
            ? VNProjectConfig.Instance.CharacterResPath
            : "VNovelizerRes/Characters";
        VNAddressablesRegistrar.RegisterAssetAtPath(assetPath, $"{category}/{characterId}");
    }

    // --- 数据 ---
    public List<CharacterProfile> AllProfiles { get; private set; } = new List<CharacterProfile>();
    public List<CharacterProfile> FilteredProfiles { get; private set; } = new List<CharacterProfile>();
    public CharacterProfile SelectedProfile { get; private set; }

    // --- 状态 ---
    public string SearchText { get; set; } = "";

    // --- 视图回调 ---
    public System.Action OnDataChanged;
    public System.Action<CharacterProfile> OnSelectionChanged;

    public void LoadAll(bool forceReload)
    {
        if (!forceReload && AllProfiles.Count > 0) return;

        AllProfiles.Clear();
        EnsureDirectory();

        var seenPaths = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);

        // Addressables 托管模式：类别 Label 注册条目（角色 SO 可保存在项目内任意位置，
        // 只要注册过就出现在列表里——物理位置与索引无关）
        string category = VNProjectConfig.Instance != null ? VNProjectConfig.Instance.CharacterResPath : null;
        if (!string.IsNullOrEmpty(category) && VNAddressablesRegistrar.IsManagedMode)
        {
            foreach (var entry in VNAddressablesRegistrar.GetCategoryEntries(category))
            {
                var p = AssetDatabase.LoadAssetAtPath<CharacterProfile>(entry.AssetPath);
                if (p != null && seenPaths.Add(entry.AssetPath)) AllProfiles.Add(p);
            }
        }

        // 类别文件夹扫描（默认落点 + 未注册资产的兜底，与旧行为一致）
        string[] guids = AssetDatabase.FindAssets("t:CharacterProfile", new[] { CHARACTER_PATH });
        foreach (string guid in guids)
        {
            string assetPath = AssetDatabase.GUIDToAssetPath(guid);
            if (!seenPaths.Add(assetPath)) continue;
            var p = AssetDatabase.LoadAssetAtPath<CharacterProfile>(assetPath);
            if (p != null) AllProfiles.Add(p);
        }

        ApplyFilter();
    }

    private void EnsureDirectory()
    {
        if (!Directory.Exists(CHARACTER_PATH))
        {
            Directory.CreateDirectory(CHARACTER_PATH);
            AssetDatabase.Refresh();
        }
    }

    public void ApplyFilter()
    {
        if (string.IsNullOrEmpty(SearchText))
            FilteredProfiles = new List<CharacterProfile>(AllProfiles);
        else
            FilteredProfiles = AllProfiles
                .Where(p => (p.CharacterID?.ToLower().Contains(SearchText.ToLower()) == true) ||
                            (p.EditorLabel?.ToLower().Contains(SearchText.ToLower()) == true))
                .ToList();

        OnDataChanged?.Invoke();

        // 如果当前选中的不在过滤结果中，清除选中
        if (SelectedProfile != null && !FilteredProfiles.Contains(SelectedProfile))
        {
            SelectProfile(null);
        }
    }

    public void SelectProfile(CharacterProfile profile)
    {
        SelectedProfile = profile;
        OnSelectionChanged?.Invoke(profile);
    }

    /// <summary>
    /// 新建角色（类型分发）：extension 为 null = 普通立绘角色；
    /// 否则由扩展（如 Live2D）创建并初始化对应类型的资产实例。
    /// </summary>
    public void CreateNewCharacter(ICharacterTypeExtension extension)
    {
        EnsureDirectory();

        // 保存位置由用户自选（SaveFilePanelInProject 限定项目内）：
        // 物理位置与运行时索引无关（注册走 Addressables 地址/Label），默认落点仍是角色类别目录
        string title = extension == null ? "新建角色" : $"新建{extension.TypeName}";
        string path = EditorUtility.SaveFilePanelInProject(
            title, "NewCharacter", "asset",
            "选择角色资产的保存位置。\n文件名 = 角色ID（剧本 Speaker / CharLeft 等列引用的名字），\n保存在项目内任意位置均可。",
            CHARACTER_PATH);
        if (string.IsNullOrEmpty(path)) return; // 用户取消

        string characterId = Path.GetFileNameWithoutExtension(path);
        if (File.Exists(path))
        {
            EditorUtility.DisplayDialog("无法新建角色", "该位置已有资产，请选择新文件名。", "确定");
            return;
        }
        if (!CanUseId(characterId, null)) return;

        CharacterProfile newProfile;
        if (extension != null)
        {
            // 扩展类型（Live2D 等）：实例由扩展创建并初始化（落盘/地址注册由核心统一处理）
            newProfile = extension.CreateProfileAsset(path, characterId);
            if (newProfile == null)
            {
                Debug.LogError($"[CharacterEditor] 扩展 '{extension.TypeName}' 未能创建角色资产实例");
                return;
            }
        }
        else
        {
            newProfile = ScriptableObject.CreateInstance<CharacterProfile>();
            newProfile.CharacterID = characterId;
            // 新建角色自带默认分组
            newProfile.ElementSpriteGroups.Add(new ElementSpriteGroup { Group = CharacterProfile.DefaultGroupName });
            newProfile.HeadSpriteGroups.Add(new ElementSpriteGroup { Group = CharacterProfile.DefaultGroupName });
        }

        AssetDatabase.CreateAsset(newProfile, path);
        AssetDatabase.SaveAssets();

        // 创建即注册进 Addressables（键 = 类别前缀/角色ID，与运行时 LoadAll 的 Label 检索一致；
        // 未初始化 Addressables 的项目自动跳过，靠 Resources 兜底）
        RegisterCharacterAddress(path, characterId);

        LoadAll(true);

        // 选中新建的角色
        var created = AllProfiles.FirstOrDefault(p => p.CharacterID == newProfile.CharacterID);
        if (created != null)
        {
            SearchText = "";
            ApplyFilter();
            SelectProfile(created);
        }
    }

    public void DuplicateCharacter(CharacterProfile profile)
    {
        if (profile == null) return;
        string path = AssetDatabase.GetAssetPath(profile);
        string newPath = AssetDatabase.GenerateUniqueAssetPath(path);

        if (!CanUseId(Path.GetFileNameWithoutExtension(newPath), null)) return;
        if (AssetDatabase.CopyAsset(path, newPath))
        {
            var copy = AssetDatabase.LoadAssetAtPath<CharacterProfile>(newPath);
            if (copy != null)
            {
                copy.CharacterID = Path.GetFileNameWithoutExtension(newPath);
                EditorUtility.SetDirty(copy);
                AssetDatabase.SaveAssets();

                // 复制出的新角色同样注册进 Addressables
                RegisterCharacterAddress(newPath, copy.CharacterID);

                LoadAll(true);
                SelectProfile(copy);
            }
        }
    }

    public void DeleteCharacter(CharacterProfile profile)
    {
        if (profile == null) return;
        string path = AssetDatabase.GetAssetPath(profile);
        if (!ScriptReferences.Confirm("删除角色 " + profile.CharacterID, profile.CharacterID,
            path + "\n将移至系统回收站。")) return;
        if (!AssetDatabase.MoveAssetToTrash(path))
        {
            EditorUtility.DisplayDialog("未删除角色", "无法移至回收站，请检查文件权限。", "确定");
            return;
        }
        SelectProfile(null);
        LoadAll(true);
    }

    private static bool CanUseId(string id, CharacterProfile except)
    {
        if (string.IsNullOrWhiteSpace(id) || id != id.Trim() || id.EndsWith(".") ||
            id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.IndexOfAny(new[] { '#', ',', '(', ')' }) >= 0)
        {
            EditorUtility.DisplayDialog("无效的角色 ID", "请检查文件名、首尾空格和剧本分隔符 # , ( )。", "确定");
            return false;
        }
        foreach (string guid in AssetDatabase.FindAssets("t:CharacterProfile"))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var other = AssetDatabase.LoadAssetAtPath<CharacterProfile>(path);
            if (other == null || other == except ||
                !string.Equals(other.CharacterID, id, System.StringComparison.OrdinalIgnoreCase)) continue;
            EditorUtility.DisplayDialog("角色 ID 已存在", id + "\n" + path, "确定");
            return false;
        }
        return true;
    }

    public void RenameCharacter(CharacterProfile profile, string newName)
    {
        if (profile == null || newName == profile.CharacterID || !CanUseId(newName, profile)) return;
        string path = AssetDatabase.GetAssetPath(profile);
        if (!ScriptReferences.Confirm($"修改角色 ID  {profile.CharacterID} → {newName}", profile.CharacterID,
            "将同时修改资产文件名。只想更改列表中的名称，请使用「编辑器显示名」。")) return;
        string error = AssetDatabase.RenameAsset(path, newName);
        if (!string.IsNullOrEmpty(error))
        {
            EditorUtility.DisplayDialog("无法改名", error, "确定");
            return;
        }
        profile.CharacterID = newName;
        EditorUtility.SetDirty(profile);
        AssetDatabase.SaveAssetIfDirty(profile);
        RegisterCharacterAddress(AssetDatabase.GetAssetPath(profile), newName);
        LoadAll(true);
    }

    public string GetCharacterPath()
    {
        return CHARACTER_PATH;
    }
}
