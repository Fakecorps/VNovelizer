using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;

/// <summary>
/// 【本地化重构 P1】翻译表全自动导入：监听翻译表目录与剧本 CSV 目录的 .csv 变化，
/// 变化后防抖触发 <see cref="VNTranslationAggregator.Aggregate"/>（保存即聚合，开发期零操作）。
///
/// <para>防重入与防抖：</para>
/// <list type="bullet">
/// <item>聚合写出的产物在 Generated 目录，不在监听目录内 → 不触发自身再聚合；</item>
/// <item>聚合器内部另有 _aggregating 标志兜底；</item>
/// <item>0.5s 防抖合并批量导入（一次保存触发多次 postprocess）。</item>
/// </list>
/// </summary>
public class VNTranslationImportPostprocessor : AssetPostprocessor
{
    // Generated templates are imported synchronously as files. The batch dialog owns
    // the decision to aggregate them into Unity tables, including on cancellation.
    private static readonly HashSet<string> BatchPaths = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);

    internal static void ImportBatchFiles(List<string> generated)
    {
        if (generated.Count == 0) return;
        try
        {
            foreach (string path in generated)
            {
                string asset = VNTranslationTablePaths.ToAssetsRelativePath(path);
                if (asset != null) BatchPaths.Add(asset);
            }
            if (BatchPaths.Count > 0) AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }
        finally { BatchPaths.Clear(); }
    }

    private const double DebounceSeconds = 0.5;

    private static bool _scheduled;
    private static double _pendingTime;

    private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets,
        string[] movedAssets, string[] movedFromAssetPaths)
    {
        if (!VNProjectConfig.TryGetInstance(out var config))
            return;
        if (!config.EnableLocalization)
            return;

        string translationFolder = config.GetTranslationFolderPath().TrimEnd('/', '\\');
        string csvFolder = (config.GetCsvOutputPath() ?? "").TrimEnd('/', '\\');

        var all = importedAssets
            .Concat(deletedAssets ?? new string[0])
            .Concat(movedAssets ?? new string[0]);

        bool relevant = false;
        foreach (var path in all)
        {
            if (path == null || BatchPaths.Contains(path) || !path.EndsWith(".csv", System.StringComparison.OrdinalIgnoreCase))
                continue;

            if ((translationFolder.Length > 0 &&
                 path.StartsWith(translationFolder + "/", System.StringComparison.OrdinalIgnoreCase)) ||
                (csvFolder.Length > 0 &&
                 path.StartsWith(csvFolder + "/", System.StringComparison.OrdinalIgnoreCase)))
            {
                relevant = true;
                break;
            }
        }

        if (!relevant)
            return;

        ScheduleAggregate();
    }

    private static void ScheduleAggregate()
    {
        _pendingTime = EditorApplication.timeSinceStartup + DebounceSeconds;
        if (_scheduled)
            return;

        _scheduled = true;
        EditorApplication.update += DebouncedTick;
    }

    private static void DebouncedTick()
    {
        if (EditorApplication.timeSinceStartup < _pendingTime)
            return;

        _scheduled = false;
        EditorApplication.update -= DebouncedTick;
        VNTranslationAggregator.Aggregate();
    }

    // 【2026-10-21】手动「导入翻译表」菜单已删除——管理器标题栏「立即导入翻译表」为唯一手动入口
    //（自动导入仍由本 Postprocessor 保存即触发，不受影响）。
}
