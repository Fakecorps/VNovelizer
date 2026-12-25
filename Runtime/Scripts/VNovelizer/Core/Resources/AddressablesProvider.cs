#if VN_ADDRESSABLES
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using VNovelizer.Core.Diagnostics;

/// <summary>
/// 基于 Unity Addressables 的提供者（安装 com.unity.addressables 后启用，位于链首）。
///
/// 键约定：
/// - 地址 = 资源键（如 "VNovelizerRes/Backgrounds/Beach"），由编辑器端
///   VNAddressablesRegistrar 在注册资产时写入，运行时按同一键查询；
/// - 批量加载（LoadAll）按类别 Label 检索（Label = VNResourceKeys.CategoryToLabel(类别)）。
///
/// 初始化与噪声策略（重要经验教训）：
/// - Addressables 运行时是惰性初始化：ResourceLocators 在首次实际加载
///   （InitializeAsync 完成）之后才有内容。曾用"加载前查 locator 预检键是否存在"
///   来抑制 InvalidKeyException 日志噪声——结果预检在初始化前恒返回"未注册"，
///   且短路了本可触发初始化的加载调用，形成自锁（所有键永远加载失败）。已移除；
/// - 空类别（Label 无条目）的噪声改由编辑器注入的 <see cref="LabelProbe"/> 抑制
///   （直接查编辑器 Addressables 设置，与运行时初始化无关）；
/// - 单个键未注册时 Addressables 内部会打印一次 InvalidKeyException——由链上回退
///   与 VNResourceService 的全链未命中警告兜底，属可接受的诊断信息；
/// - <see cref="WarmupInitialization"/> 在场景加载前预热初始化（编辑器内跟随探针，
///   非 Fast 模式不预热——初始化注定失败，不值得制造错误日志），
///   使启动期的同步加载多数能命中已就绪的 locator。
///
/// 句柄管理：
/// - 内部按 "key|类型" 缓存句柄，重复加载同一资源复用句柄（Addressables 自带引用计数）；
/// - <see cref="Release(string)"/> 释放该 key 缓存的全部句柄（含 Label 批量句柄）。
///
/// 可用性判定：
/// - 编辑器：经 <see cref="EditorAvailabilityProbe"/> 探针（设置资产 + VNovelizer 组 +
///   Play Mode Script 为 Use Asset Database (fastest)——同步安全模式）；
/// - 构建包：由 Addressables 自身串接初始化和加载，按本次资源请求的结果回退。
/// </summary>
public class AddressablesProvider : IVNResourceProvider, IDisposable
{
    /// <summary>
    /// 编辑器可用性探针：返回 true 表示编辑器内应启用本提供者
    /// （设置资产 + VNovelizer 组 + Play Mode Script 为 Fast 模式）。
    /// 由编辑器程序集 VNResourceEditorProbe 经 [InitializeOnLoad] 注入。
    /// </summary>
    public static Func<bool> EditorAvailabilityProbe;

    /// <summary>
    /// 类别 Label 非空探针：返回 true 表示该 Label 下已注册至少一个条目。
    /// 由编辑器程序集注入（直接查编辑器设置，无运行时初始化依赖）——
    /// 用于 LoadAll 的空类别噪声抑制；构建包内为 null（直接加载）。
    /// </summary>
    public static Func<string, bool> LabelProbe;

    /// <summary>
    /// 键存在性探针：返回 true 表示该地址已在 Addressables 设置中注册（任意组）。
    /// 由编辑器程序集注入（直接查编辑器设置的组条目）——注意与曾被移除的
    /// "运行时 locator 预检"有本质区别：那个依赖惰性初始化的 ResourceLocators，
    /// 预检恒 false 并短路本应触发初始化的加载，形成自锁；本探针读编辑器设置，
    /// 无运行时初始化依赖，不存在自锁问题。
    /// 用途：键未注册时静默回退链上下一环，抑制 Addressables 内部打印的
    /// InvalidKeyException 日志噪声；构建包内为 null（直接加载）。
    /// </summary>
    public static Func<string, bool> KeyProbe;

    private const string LabelCachePrefix = "label:";

    /// <summary>"key|TypeName" 或 "label:category|TypeName" → handle</summary>
    private sealed class Entry
    {
        public AsyncOperationHandle Handle;
        public Action Cancel;
        public object Operation;
    }

    private readonly Dictionary<string, Entry> _handles = new Dictionary<string, Entry>();
    private bool _disposed;
#if UNITY_EDITOR
    private bool? _editorAvailable;
#endif

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void WarmupInitialization()
    {
        if (!Application.isPlaying) return;
        try
        {
#if UNITY_EDITOR
            if (EditorAvailabilityProbe == null || !EditorAvailabilityProbe()) return;
#endif
            // 预热只发起一次自动释放的请求。实际加载由 Addressables 串接到初始化，
            // 不等待或读取可能已自动释放的初始化句柄，也不永久缓存失败。
            Addressables.InitializeAsync();
        }
        catch (Exception e) { Debug.LogWarning($"[AddressablesProvider] 预热失败：{e.Message}"); }
    }

    public string Name => "Addressables";
    public void Initialize() { }

    public bool IsAvailable
    {
        get
        {
            if (_disposed) return false;
#if UNITY_EDITOR
            if (!_editorAvailable.HasValue)
            {
                try { _editorAvailable = EditorAvailabilityProbe?.Invoke() == true; }
                catch { return false; }
            }
            return _editorAvailable.Value;
#else
            return true;
#endif
        }
    }

    private void Remove(string cacheKey, Entry entry)
    {
        if (!_handles.TryGetValue(cacheKey, out var current) || current != entry) return;
        _handles.Remove(cacheKey);
        if (entry.Handle.IsValid()) Addressables.Release(entry.Handle);
        entry.Cancel?.Invoke();
    }

    private void Finish<T>(string cacheKey, Entry entry, VNLoadOperation<T> op) where T : UnityEngine.Object
    {
        if (op.IsDone || !_handles.TryGetValue(cacheKey, out var current) || current != entry) return;
        var h = entry.Handle;
        if (h.IsValid() && h.Status == AsyncOperationStatus.Succeeded && h.Result is T asset && asset != null)
        {
            entry.Cancel = null;
            op.Complete(asset);
        }
        else Remove(cacheKey, entry);
    }

    public T Load<T>(string key) where T : UnityEngine.Object
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        // WebGL 不支持同步等待。同步 API 仅允许读取已就绪的资源。
        if (string.IsNullOrEmpty(key) || !IsAvailable) return null;
        return _handles.TryGetValue(BuildCacheKey(key, typeof(T)), out var cached) &&
               cached.Operation is VNLoadOperation<T> ready ? ready.Asset : null;
#else
        var op = LoadAsync<T>(key);
        if (op.IsDone) return op.Asset;
        string cacheKey = BuildCacheKey(key, typeof(T));
        if (!_handles.TryGetValue(cacheKey, out var entry)) return null;
        try
        {
            if (!entry.Handle.IsDone) entry.Handle.WaitForCompletion();
            if (entry.Handle.IsValid() && entry.Handle.IsDone) Finish(cacheKey, entry, op);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AddressablesProvider] 同步加载 {key} 失败：{e.Message}");
            Remove(cacheKey, entry);
        }
        return op.Asset;
#endif
    }

    public VNLoadOperation<T> LoadAsync<T>(string key) where T : UnityEngine.Object
    {
        string cacheKey = BuildCacheKey(key, typeof(T));
        if (_handles.TryGetValue(cacheKey, out var cached))
        {
            if (cached.Handle.IsValid() && cached.Operation is VNLoadOperation<T> existing) return existing;
            Remove(cacheKey, cached);
        }
        var op = new VNLoadOperation<T>(key);
        if (string.IsNullOrEmpty(key) || !IsAvailable) { op.Complete(null); return op; }
#if UNITY_EDITOR
        if (IsKeyUnregistered(key)) { op.Complete(null); return op; }
#endif
        var entry = new Entry { Operation = op, Cancel = () => op.Complete(null) };
        try
        {
            var handle = Addressables.LoadAssetAsync<T>(key);
            entry.Handle = handle;
            _handles.Add(cacheKey, entry);
            op.SetProgressSource(() => handle.IsValid() ? handle.PercentComplete : 0f);
            if (handle.IsDone) Finish(cacheKey, entry, op);
            else handle.Completed += _ => Finish(cacheKey, entry, op);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AddressablesProvider] 加载 {key} 失败：{e.Message}");
            Remove(cacheKey, entry);
            op.Complete(null);
        }
        return op;
    }

    public IList<T> LoadAll<T>(string category) where T : UnityEngine.Object
    {
        if (string.IsNullOrEmpty(category) || !IsAvailable) return null;
        string cacheKey = LabelCachePrefix + BuildCacheKey(category, typeof(T));
        if (_handles.TryGetValue(cacheKey, out var cached))
            return cached.Handle.IsValid() && cached.Handle.Status == AsyncOperationStatus.Succeeded
                ? cached.Handle.Result as IList<T> : null;
#if !UNITY_WEBGL || UNITY_EDITOR
        var entry = new Entry();
        try
        {
            string label = VNResourceKeys.CategoryToLabel(category);
            if (LabelProbe != null && !LabelProbe(label)) return null;
            var handle = Addressables.LoadAssetsAsync<T>(label, null, true);
            entry.Handle = handle;
            _handles.Add(cacheKey, entry);
            if (!handle.IsDone) handle.WaitForCompletion();
            if (handle.IsValid() && handle.Status == AsyncOperationStatus.Succeeded && handle.Result?.Count > 0)
                return handle.Result;
        }
        catch (Exception e) { Debug.LogWarning($"[AddressablesProvider] 加载 {category} 失败：{e.Message}"); }
        Remove(cacheKey, entry);
#endif
        return null;
    }

    public void Release(string key)
    {
        if (string.IsNullOrEmpty(key)) return;
        foreach (var pair in new List<KeyValuePair<string, Entry>>(_handles))
            if (pair.Key.StartsWith(key + "|", StringComparison.Ordinal) ||
                pair.Key.StartsWith(LabelCachePrefix + key + "|", StringComparison.Ordinal))
                Remove(pair.Key, pair.Value);
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var pair in new List<KeyValuePair<string, Entry>>(_handles))
            Remove(pair.Key, pair.Value);
    }

    private static string BuildCacheKey(string key, Type assetType)
    {
        return key + "|" + (assetType != null ? assetType.FullName : "Object");
    }

#if UNITY_EDITOR
    /// <summary>
    /// 编辑器键探针判定：true = 该键确认未注册（应静默回退，不发起加载）。
    /// 探针未注入或探针自身异常时返回 false（放行，交给加载结果裁决——
    /// 宁可多一次无效加载，不可误杀有效键）。
    /// </summary>
    private static bool IsKeyUnregistered(string key)
    {
        var probe = KeyProbe;
        if (probe == null) return false;
        try { return !probe(key); }
        catch { return false; }
    }
#endif
}
#endif
