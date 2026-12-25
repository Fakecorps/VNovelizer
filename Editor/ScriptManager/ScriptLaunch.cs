using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using VNovelizer.Editor.RowPerformanceEditor;

[InitializeOnLoad]
internal static class ScriptLaunch
{
    static ScriptLaunch()
    {
        EditorApplication.playModeStateChanged += state =>
        {
            if (state == PlayModeStateChange.EnteredEditMode || state == PlayModeStateChange.ExitingPlayMode)
                VNRuntimeInitializer.ClearPreview();
        };
        EditorApplication.delayCall += ClearIfCancelled;
    }

    private static void ClearIfCancelled()
    {
        if (!EditorApplication.isPlayingOrWillChangePlaymode) VNRuntimeInitializer.ClearPreview();
    }

    internal static bool TryRun(string csv, string line, out string problem)
    {
        if (!Check(csv,line,true,out problem)) return false;
        VNRuntimeInitializer.Preview(Path.GetFileNameWithoutExtension(csv),line?.Trim() ?? "");
        EditorApplication.delayCall += ClearIfCancelled;
        return true;
    }

    internal static bool Check(string csv, string line, bool offerRegistration, out string error)
    {
        error = null;
        try
        {
            if (string.IsNullOrEmpty(csv) || !File.Exists(csv))
                throw new IOException("找不到剧本 CSV，请先在剧本管理器中转换。");
            csv = ScriptFiles.AssetPath(csv);
            var document = new RowScriptDocument(csv);
            if (document.Rows.Count == 0) throw new IOException("剧本没有可播放行，请先写入台词。");
            if (!string.IsNullOrWhiteSpace(line)) document.GetCommand(line);
            string key = VNProjectConfig.Instance.VNScriptResPath.TrimEnd('/') + "/" + Path.GetFileNameWithoutExtension(csv);
            string current = VNEditorResourceResolver.KeyToAssetPath(key);
            if (!string.IsNullOrEmpty(current) && !ScriptFiles.Paths.Equals(current,csv))
                throw new IOException($"播放地址 {key} 已指向 {current}。请在资源管理器核对同名文件。");
            if (string.IsNullOrEmpty(current))
            {
                if (!offerRegistration || EditorApplication.isPlaying || Application.isBatchMode ||
                    !EditorUtility.DisplayDialog("剧本还没有播放地址",csv + "\n→ " + key,"登记此 CSV","取消"))
                    throw new IOException($"缺少播放地址 {key}。请在编辑模式登记此 CSV。");
                var failure = VNAddressablesRegistrar.RegisterAssetAtPathChecked(csv,key);
                if (failure != null) throw new IOException(failure);
                if (!ScriptFiles.Paths.Equals(VNEditorResourceResolver.KeyToAssetPath(key),csv))
                    throw new IOException("登记后地址仍不匹配，请检查项目设置。");
            }
            if (AssetDatabase.LoadAssetAtPath<TextAsset>(csv) == null)
                throw new IOException("Unity 尚未导入剧本，请刷新后重试。");
            return true;
        }
        catch (Exception e) { error = e.Message; return false; }
    }

    internal static void CheckDefault(VNProjectConfig config)
    {
        string target = config.DefaultScriptName?.Trim();
        if (string.IsNullOrEmpty(target)) { EditorUtility.DisplayDialog("默认开局","选择一个剧本，点击「设为默认开局」。","好"); return; }
        string csv = VNScriptCsvLocator.FindCsvPath(target);
        bool ok = Check(csv,config.DefaultLineId,true,out string error);
        EditorUtility.DisplayDialog("默认开局",ok ? $"地址和行号就绪 · {target}" : error, "好");
    }
}

internal sealed class VNCheckStartScript : IPreprocessBuildWithReport
{
    public int callbackOrder => 0;
    public void OnPreprocessBuild(BuildReport report)
    {
        if (!VNProjectConfig.TryGetInstance(out var cfg) || string.IsNullOrWhiteSpace(cfg.DefaultScriptName)) return;
        if (!ScriptLaunch.Check(VNScriptCsvLocator.FindCsvPath(cfg.DefaultScriptName.Trim()),cfg.DefaultLineId,false,out string message))
            throw new BuildFailedException("VNovelizer 默认开局检查失败：" + message);
    }
}
