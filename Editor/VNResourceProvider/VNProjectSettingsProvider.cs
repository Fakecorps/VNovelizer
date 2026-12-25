using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 项目设置页：Edit → Project Settings → VNovelizer（方案 A：配置数据存于
/// Assets/Resources/VNProjectConfig.asset，Project Settings 窗口作为编辑入口）。
///
/// - UI 入口挂进 Unity Project Settings 窗口（用户不必去 Assets 里找配置资产）；
/// - 数据本体仍是 Assets/Resources/VNProjectConfig.asset（运行时零成本读取通道，
///   Project Settings 只是 UI 入口，不存数据）；
/// - 首次打开自动创建配置资产（用户主动行为）。
///
/// 本版按功能拆分为子页面（左侧导航 + 右侧内容），与 Unity 标准 Project Settings
/// 风格保持一致。子页面归并依据：相关功能的字段集中展示，避免一个长列表无重点。
/// </summary>
internal class VNProjectSettingsProvider : SettingsProvider
{
    private const string ConfigPath = "Assets/Resources/VNProjectConfig.asset";
    private Editor _editor;
    private VNProjectConfig _config;

    private enum SubPage { Resources, Localization, Security, Theater, UIPrefabs, Vfx }
    private SubPage _currentPage = SubPage.Resources;

    private static readonly string[] PageLabels =
    {
        "资源 / Resources",
        "本地化 / Localization",
        "加密 / Security",
        "剧场 / Theater",
        "UI 模板 / UI Prefabs",
        "VFX / VFX"
    };

    private VNProjectSettingsProvider(string path, SettingsScope scope = SettingsScope.Project)
        : base(path, scope) { }

    [SettingsProvider]
    public static SettingsProvider CreateProvider()
    {
        var provider = new VNProjectSettingsProvider("Project/VNovelizer")
        {
            label = "VNovelizer",
            keywords = new[] { "VNovelizer", "VN", "Visual Novel", "剧本", "UI 模板" }
        };
        return provider;
    }

    public override void OnActivate(string searchContext, UnityEngine.UIElements.VisualElement rootElement)
    {
        _config = LoadOrCreateConfig();
        if (_config != null)
        {
            _editor = Editor.CreateEditor(_config);
        }
    }

    public override void OnTitleBarGUI()
    {
        if (_config != null)
        {
            GUILayout.Space(4);
            if (GUILayout.Button("在 Project 中定位", EditorStyles.miniButton, GUILayout.Width(110)))
            {
                Selection.activeObject = _config;
                EditorGUIUtility.PingObject(_config);
            }
        }
    }

    public override void OnGUI(string searchContext)
    {
        if (_config == null)
        {
            EditorGUILayout.HelpBox("已有项目配置无法加载，已停止自动创建。若旧版配置丢失脚本引用，可先备份再修复。修复后可回到行演出编辑器重试 Excel。", MessageType.Warning);
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button("备份并修复旧配置引用", GUILayout.Width(185)))
                {
                    try
                    {
                        _config = RepairLegacyConfig();
                        _editor = Editor.CreateEditor(_config);
                    }
                    catch (Exception e) { Debug.LogError($"[VNProjectSettings] 配置修复失败：{e.Message}"); }
                }
            }
            return;
        }

        EditorGUILayout.Space(2);
        EditorGUILayout.BeginHorizontal();

        // 左侧：子页面导航
        DrawSubPageSidebar();

        // 右侧：当前子页面内容
        EditorGUILayout.BeginVertical(GUILayout.MaxWidth(800));
        DrawCurrentSubPage();
        EditorGUILayout.EndVertical();

        EditorGUILayout.EndHorizontal();
    }

    public override void OnDeactivate()
    {
        if (_editor != null)
        {
            UnityEngine.Object.DestroyImmediate(_editor);
            _editor = null;
        }
    }

    /// <summary>左侧子页面导航栏</summary>
    private void DrawSubPageSidebar()
    {
        EditorGUILayout.BeginVertical(EditorStyles.helpBox, GUILayout.Width(190));
        EditorGUILayout.LabelField("VNovelizer", EditorStyles.boldLabel);
        EditorGUILayout.Space(2);
        EditorGUILayout.LabelField("", GUI.skin.horizontalSlider);
        for (int i = 0; i < PageLabels.Length; i++)
        {
            bool isActive = (int)_currentPage == i;
            var style = isActive ? EditorStyles.miniButtonMid : EditorStyles.miniButton;
            if (GUILayout.Toggle(isActive, PageLabels[i], style) != isActive)
            {
                _currentPage = (SubPage)i;
            }
        }
        EditorGUILayout.EndVertical();
    }

    /// <summary>右侧子页面内容（按当前 _currentPage 派发到具体子页渲染）</summary>
    private void DrawCurrentSubPage()
    {
        EditorGUI.BeginChangeCheck();

        switch (_currentPage)
        {
            case SubPage.Resources:    DrawResourcesPage();    break;
            case SubPage.Localization: DrawLocalizationPage(); break;
            case SubPage.Security:     DrawSecurityPage();     break;
            case SubPage.Theater:      DrawTheaterPage();      break;
            case SubPage.UIPrefabs:    DrawUIPrefabsPage();    break;
            case SubPage.Vfx:          DrawVfxPage();          break;
        }

        if (EditorGUI.EndChangeCheck())
        {
            EditorUtility.SetDirty(_config);
            AssetDatabase.SaveAssets();
        }
    }

    // ==================== 子页面渲染 ====================

    /// <summary>资源页：路径前缀（只读）+ Excel/CSV 工作流 + 默认 Sprite</summary>
    private void DrawResourcesPage()
    {
        EditorGUILayout.LabelField("工作流", EditorStyles.boldLabel);
        DrawFields("ExcelSourceFolder", "CsvOutputFolder", "AutoConvertExcel");
        EditorGUILayout.LabelField("开局与试玩", EditorStyles.boldLabel);
        DrawFields("DefaultScriptName","DefaultLineId");
        if (GUILayout.Button("检查开局与剧本地址")) ScriptLaunch.CheckDefault(_config);
        if (GUILayout.Button("从剧本列表选择开局")) ScriptManagerWindow.ShowWindow();
        EditorGUILayout.Space(8);

        EditorGUILayout.LabelField("默认 UI 资源", EditorStyles.boldLabel);
        DrawFields("DefaultSpeakerBoxSprite", "DefaultHeadFrameSprite");
        EditorGUILayout.Space(8);

        EditorGUILayout.LabelField("引擎内部地址（只读）", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox(
            "VN 引擎内部地址前缀，正常使用无需修改。\n" +
            "如需自定义媒体资源位置，请在资源管理器窗口拖放分配（与路径无关）。",
            MessageType.Info);
        DrawFields(
            "VNScriptResPath", "BackgroundResPath", "VideoResPath", "CharacterResPath",
            "ParticalEffectPath", "AnimationPath", "FilterResPath", "ParticleResPath",
            "BgmResPath", "SFXResPath", "VoiceResPath");
    }

    /// <summary>
    /// 本地化页（分组卡片排版）：启用开关行内联（checkbox 与标签同行）；
    /// 未启用时极简展示（开关 + 一行说明），启用后语言配置 / UI 资源 / 联动入口分组展开；
    /// 与菜单「VNovelizer → 本地化」灰显联动（同一启用状态驱动），并提供「打开剧情本地化管理器」直达。
    /// </summary>
    private void DrawLocalizationPage()
    {
        // ==================== 分组 1：剧情本地化（开关 + 翻译表目录） ====================
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        EditorGUILayout.LabelField("剧情本地化", EditorStyles.boldLabel);
        EditorGUILayout.Space(2);

        bool newEnabled = EditorGUILayout.ToggleLeft(
            new GUIContent("启用剧情本地化",
                "启用后剧情文本/说话人/命令/UI 走本地化表；关闭时保持 CSV 原文行为。\n" +
                "开启后菜单 VNovelizer → 本地化 下的「剧情本地化管理器」同步可用。"),
            _config.EnableLocalization, EditorStyles.boldLabel);
        if (newEnabled != _config.EnableLocalization)
            _config.EnableLocalization = newEnabled;

        EditorGUILayout.LabelField(
            "启用后：剧情/命令文本与 UI 界面走 Unity Localization 多语言表；关闭时全部保持中文原文、零痕迹。",
            EditorStyles.miniLabel);

        EditorGUILayout.Space(6);
        DrawFields("TranslationFolder");
        EditorGUILayout.LabelField(
            "翻译表按语言子文件夹组织：…/Translations/en/Chapter1.csv、…/en/UI.csv（一种语言一个文件夹）。",
            EditorStyles.miniLabel);
        EditorGUILayout.EndVertical();

        if (!_config.EnableLocalization)
        {
            EditorGUILayout.HelpBox(
                "本地化未启用。启用后本页的语言配置、UI 本地化资源与菜单 VNovelizer → 本地化 下的" +
                "「剧情本地化管理器 / 导入翻译表」入口将同步可用。",
                MessageType.None);
            return;
        }

        EditorGUILayout.Space(6);

        // ==================== 分组 2：语言配置 ====================
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        EditorGUILayout.LabelField("语言配置", EditorStyles.boldLabel);
        EditorGUILayout.Space(2);

        // 源语言 / 目标语言：直接从 Unity Localization 已创建的 Locale 中选择，
        // 避免手输 locale 代码出错（如 zh_Hans 与标准 zh-Hans 不匹配导致"检测不到"）。
        DrawSourceLocaleField();
        EditorGUILayout.Space(4);
        DrawTargetLocalesField();
        EditorGUILayout.EndVertical();

        EditorGUILayout.Space(6);

        // ==================== 分组 3：UI 本地化资源 ====================
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        DrawUiResourceImport(_config);
        EditorGUILayout.EndVertical();

        EditorGUILayout.Space(6);

        // ==================== 联动入口 + 提示 ====================
        if (GUILayout.Button("打开剧情本地化管理器", GUILayout.Height(28)))
            VNLocalizationWindow.ShowWindow();

        EditorGUILayout.HelpBox(
            "语言候选来自 Edit → Project Settings → Localization 中已创建的 Locale 资产。\n" +
            "如需新语言（如日语 ja），先到 Unity Localization 设置页创建对应 Locale，再回到本页选择/勾选。\n" +
            "建议给每个目标 Locale 资产配置 Fallback Locale 指向源语言——翻译缺失时运行时自动回退原文。",
            MessageType.Info);
    }

    /// <summary>包内 UI 翻译表模板目录（UPM 包内文件系统绝对路径）。</summary>
    private static string PackageUiTemplateFolder => Path.GetFullPath(
        "Packages/com.fakecorps.vnovelizer/Runtime/PackageDefault/VNovelizerRes/UI_Localization");

    /// <summary>
    /// 【P3 UI 独立集合】本地化资源导入区：把包内 UI 翻译表模板复制到项目翻译表目录的语言文件夹
    /// （UI_Locale_{locale}.csv → {locale}/UI.csv），聚合进 VNUI 集合后，模板 UI 上内置的本地化组件即刻生效。
    /// 已存在（新结构或旧扁平同名表）不覆盖（保护用户已填的译文）。
    /// </summary>
    private void DrawUiResourceImport(VNProjectConfig config)
    {
        // 包内模板文件名形如 UI_Locale_en.csv → 目标语言文件夹 {en}/UI.csv（旧扁平同名表视为已导入）
        var templates = Directory.Exists(PackageUiTemplateFolder)
            ? Directory.GetFiles(PackageUiTemplateFolder, "*.csv")
            : new string[0];
        var missing = templates.Where(f =>
        {
            string locale = ParseUiTemplateLocale(Path.GetFileNameWithoutExtension(f));
            return locale != null && VNTranslationTablePaths.FindUiTableAssetPath(config, locale) == null;
        }).ToArray();

        // 状态行独占整行（文件名单独一行且可换行，避免长文件名被按钮挤截断）
        if (templates.Length == 0)
        {
            EditorGUILayout.LabelField("UI 本地化资源：模板缺失", EditorStyles.boldLabel);
        }
        else if (missing.Length == 0)
        {
            // 已全部导入：绿色状态
            var prev = GUI.color;
            GUI.color = new Color(0.35f, 0.75f, 0.4f);
            EditorGUILayout.LabelField($"UI 本地化资源：已导入 {templates.Length} 张", EditorStyles.boldLabel);
            GUI.color = prev;
            EditorGUILayout.LabelField(string.Join("、", templates.Select(Path.GetFileName)),
                EditorStyles.wordWrappedMiniLabel);
        }
        else
        {
            EditorGUILayout.LabelField($"UI 本地化资源：未导入（缺 {missing.Length} 张）", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(
                "缺失：" + string.Join("、", missing.Select(Path.GetFileName)),
                EditorStyles.wordWrappedMiniLabel);
        }

        EditorGUILayout.Space(4);

        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(new GUIContent("导入本地化资源",
                    "把包内默认 UI 翻译表复制到项目翻译表目录的语言文件夹，并聚合进 VNUI 集合。\n已存在的同名文件不会覆盖（保护你已填写的译文）。"),
                    GUILayout.Width(120)))
            {
                ImportUiResources(config, PackageUiTemplateFolder);
            }
        }
    }

    private void ImportUiResources(VNProjectConfig config, string templateFolder)
    {
        if (!Directory.Exists(templateFolder))
        {
            EditorUtility.DisplayDialog("导入本地化资源", "未找到包内 UI 翻译表模板目录。", "确定");
            return;
        }

        var templates = Directory.GetFiles(templateFolder, "*.csv");
        if (templates.Length == 0)
        {
            EditorUtility.DisplayDialog("导入本地化资源", "包内 UI 翻译表模板目录为空。", "确定");
            return;
        }

        // 【按语言文件夹分类】UI 表复制到 {locale}/UI.csv（旧扁平同名表存在视为已导入，跳过不覆盖）
        int copied = 0, skipped = 0;
        foreach (var f in templates)
        {
            string locale = ParseUiTemplateLocale(Path.GetFileNameWithoutExtension(f));
            if (locale == null)
                continue;

            if (VNTranslationTablePaths.FindUiTableAssetPath(config, locale) != null)
            {
                skipped++;
                continue;
            }

            string dest = Path.GetFullPath(VNTranslationTablePaths.GetUiTableAssetPath(config, locale));
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.Copy(f, dest);
            copied++;
        }

        // 【UI 本地化开箱即送】其余目标语言生成空译文模板：
        // 包内只有 en 现成译文，用户目标语言列表里的其他语言（如 ja）自动补
        // {locale}/UI.csv（ID + Text_Origin 照抄自包内 en 表，译文列留空待填）。
        int generated = GenerateUiTemplatesForOtherLocales(config, templateFolder);

        AssetDatabase.Refresh();

        // 【UI 本地化开箱即送】Locale 资产自动兜底：缺失的源/目标 Locale 自动创建，
        // 目标 Locale 的 fallback 链自动指向源 Locale（译文缺失时回退中文原文）。
        VNLocaleBootstrapper.EnsureLocalesAndFallbacks(config.SourceLocale, config.GetTargetLocales());

        // 新导入的资源参与聚合（VNUI 集合生成/更新）；全部跳过时也聚合一次以刷新状态
        VNTranslationAggregator.Aggregate();

        string msg = $"导入完成：新增 {copied} 张" +
                     (skipped > 0 ? $"，跳过 {skipped} 张（项目已有同名文件，不覆盖以保护译文）" : "") +
                     (generated > 0 ? $"\n已为目标语言生成 {generated} 张空译文模板（译文待填，缺失时自动回退源语言）" : "") +
                     "\n\nUI 文本已聚合进 VNUI 集合，默认模板 UI 内置的本地化组件即刻生效。";
        EditorUtility.DisplayDialog("导入本地化资源", msg, "确定");
    }

    /// <summary>
    /// 【UI 本地化开箱即送】为包内 en 表之外的目标语言生成空译文模板
    /// （{locale}/UI.csv：ID + Text_Origin 照抄包内 en 表，译文列留空）。
    /// 同名文件不覆盖（保护用户已填译文）。返回新生成数量。
    /// </summary>
    private static int GenerateUiTemplatesForOtherLocales(VNProjectConfig config, string templateFolder)
    {
        // 包内 en 表 = ID/Text_Origin 权威来源（取目录里第一张表即可，当前仅 UI_Locale_en.csv）
        string enTemplate = null;
        foreach (var f in Directory.GetFiles(templateFolder, "*.csv"))
        {
            enTemplate = f;
            break;
        }
        if (enTemplate == null || !File.Exists(enTemplate))
            return 0;

        string[] sourceLines;
        try
        {
            sourceLines = File.ReadAllLines(enTemplate);
        }
        catch (System.Exception)
        {
            return 0;
        }
        if (sourceLines.Length < 2)
            return 0;

        var targetLocales = config.GetTargetLocales();
        int generated = 0;
        foreach (var locale in targetLocales)
        {
            if (string.IsNullOrEmpty(locale) || locale.Equals("en", System.StringComparison.OrdinalIgnoreCase))
                continue;

            string dest = Path.GetFullPath(VNTranslationTablePaths.GetUiTableAssetPath(config, locale));
            if (VNTranslationTablePaths.FindUiTableAssetPath(config, locale) != null)
                continue; // 已有同名文件：不覆盖（保护译文）

            // 表头换成该语言；数据行照抄 ID + Text_Origin（不含 en 译文列）
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"ID,Text_Origin,{locale}");
            for (int i = 1; i < sourceLines.Length; i++)
            {
                if (string.IsNullOrEmpty(sourceLines[i]))
                    continue;
                var cols = ScriptParser.SplitCSV(sourceLines[i]);
                if (cols.Length < 2 || string.IsNullOrEmpty(cols[0]))
                    continue;
                sb.AppendLine(string.Join(",",
                    VNTranslationTemplateGenerator.EscapeCsvField(cols[0].Trim()),
                    VNTranslationTemplateGenerator.EscapeCsvField(cols[1].Trim()),
                    ""));
            }

            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.WriteAllText(dest, sb.ToString(), new System.Text.UTF8Encoding(true));
            generated++;
        }

        return generated;
    }


    /// <summary>包内 UI 模板文件名（UI_Locale_en）→ locale 代码（en）。非该格式返回 null。</summary>
    private static string ParseUiTemplateLocale(string fileNameWithoutExt)
    {
        if (string.IsNullOrEmpty(fileNameWithoutExt) ||
            !fileNameWithoutExt.StartsWith(VNTranslationTablePaths.UiLegacyPrefix + "_", System.StringComparison.OrdinalIgnoreCase))
            return null;
        string locale = fileNameWithoutExt.Substring(VNTranslationTablePaths.UiLegacyPrefix.Length + 1);
        return string.IsNullOrEmpty(locale) ? null : locale;
    }

    /// <summary>源语言：下拉选择 Unity Localization 已创建的 Locale（旧值未匹配时兜底显示 + 警告）。</summary>
    private void DrawSourceLocaleField()
    {
        var locales = GetProjectLocales();
        string current = (_config.SourceLocale ?? "").Trim();

        if (locales.Count == 0)
        {
            _config.SourceLocale = EditorGUILayout.TextField("源语言 (Text_Origin)", current);
            EditorGUILayout.HelpBox(
                "未检测到任何 Locale 资产。请先到 Edit → Project Settings → Localization 创建源语言 Locale" +
                "（如 zh-Hans），创建后回到本页下拉选择。", MessageType.Warning);
            return;
        }

        var displayNames = new List<string>();
        var codes = new List<string>();
        int selected = -1;

        for (int i = 0; i < locales.Count; i++)
        {
            string code = locales[i].Identifier.Code;
            if (string.IsNullOrEmpty(code))
                continue;
            codes.Add(code);
            displayNames.Add(LocaleDisplayName(locales[i]));
            if (selected < 0 && string.Equals(code, current, StringComparison.OrdinalIgnoreCase))
                selected = i;
        }

        bool unmatched = false;
        if (codes.Count == 0)
        {
            // 防御：Locale 列表存在但全部无 code（异常状态），回退手输
            _config.SourceLocale = EditorGUILayout.TextField("源语言 (Text_Origin)", current);
            return;
        }

        if (selected < 0 && current.Length > 0)
        {
            // 旧配置值不在候选列表（Locale 尚未创建，或填错代码如 zh_Hans）：追加一项让其可见并可重选
            codes.Add(current);
            displayNames.Add($"⚠ {current}（未在 Unity Localization 中找到）");
            selected = displayNames.Count - 1;
            unmatched = true;
        }

        int newSelected = EditorGUILayout.Popup("源语言 (Text_Origin)", selected, displayNames.ToArray());
        if (newSelected != selected && newSelected >= 0 && newSelected < codes.Count)
        {
            _config.SourceLocale = codes[newSelected];
            // 源语言不需要翻译表：从目标语言中自动剔除
            RemoveFromTargets(_config.SourceLocale);
        }

        // 仅在配置值尚未修正时提示（选新值后下一帧自动消失）
        if (unmatched && newSelected == selected)
        {
            EditorGUILayout.HelpBox(
                "当前源语言代码未匹配到任何 Locale 资产，聚合导入会被跳过。请从下拉中重新选择。" +
                (current.Contains("_")
                    ? "\n注意：locale 代码使用连字符，应为 zh-Hans 而不是 zh_Hans。"
                    : ""),
                MessageType.Warning);
        }
    }

    /// <summary>目标语言：多选 Unity Localization 已创建的 Locale（源语言除外；旧值未匹配时 ⚠ 兜底）。</summary>
    private void DrawTargetLocalesField()
    {
        var locales = GetProjectLocales();
        string source = (_config.SourceLocale ?? "").Trim();
        var selected = new HashSet<string>(_config.GetTargetLocales(), StringComparer.OrdinalIgnoreCase);

        if (locales.Count == 0)
        {
            _config.TargetLocales = EditorGUILayout.TextField("目标语言列表（逗号分隔）", _config.TargetLocales ?? "");
            return; // 源语言字段已有"未检测到 Locale"提示
        }

        EditorGUILayout.LabelField("目标语言列表（生成翻译模板的语言）", EditorStyles.miniLabel);

        bool changed = false;
        var candidateCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var l in locales)
        {
            string code = l.Identifier.Code;
            if (string.IsNullOrEmpty(code))
                continue;
            if (string.Equals(code, source, StringComparison.OrdinalIgnoreCase))
                continue; // 源语言不需要翻译表

            candidateCodes.Add(code);
            bool on = selected.Contains(code);
            bool newOn = GUILayout.Toggle(on, "  " + LocaleDisplayName(l));
            if (newOn != on)
            {
                if (newOn) selected.Add(code); else selected.Remove(code);
                changed = true;
            }
        }

        // 旧配置值不在候选列表（Locale 尚未创建）：⚠ 显示，取消勾选即从配置移除
        foreach (var stale in selected.Where(c => !candidateCodes.Contains(c)).ToList())
        {
            bool newOn = GUILayout.Toggle(true, $"  ⚠ {stale}（未在 Unity Localization 中找到）");
            if (!newOn)
            {
                selected.Remove(stale);
                changed = true;
            }
        }

        if (candidateCodes.Count == 0)
        {
            EditorGUILayout.HelpBox(
                "除源语言外没有其他 Locale 可选。请先到 Edit → Project Settings → Localization 创建目标语言 Locale（如 en、ja）。",
                MessageType.Info);
        }

        if (changed)
            _config.TargetLocales = string.Join(",", selected);
    }

    /// <summary>Unity Localization 已创建的 Locale 资产列表（空 = 未创建任何 Locale）。</summary>
    private static List<UnityEngine.Localization.Locale> GetProjectLocales()
    {
        var result = new List<UnityEngine.Localization.Locale>();
        try
        {
            var locales = UnityEditor.Localization.LocalizationEditorSettings.GetLocales();
            if (locales != null)
            {
                foreach (var l in locales)
                    if (l != null)
                        result.Add(l);
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[VNProjectSettings] 读取 Unity Localization Locale 列表失败：{e.Message}");
        }
        return result;
    }

    /// <summary>Locale 显示名：名称（code），如 简体中文（zh-Hans）。</summary>
    private static string LocaleDisplayName(UnityEngine.Localization.Locale locale)
    {
        string code = locale.Identifier.Code;
        return string.IsNullOrEmpty(locale.LocaleName) ? code : $"{locale.LocaleName}（{code}）";
    }

    /// <summary>从目标语言列表中剔除指定 locale（源语言变更时联动）。</summary>
    private void RemoveFromTargets(string localeCode)
    {
        if (string.IsNullOrEmpty(localeCode) || string.IsNullOrEmpty(_config.TargetLocales))
            return;
        var keep = _config.GetTargetLocales()
            .Where(c => !string.Equals(c, localeCode, StringComparison.OrdinalIgnoreCase));
        _config.TargetLocales = string.Join(",", keep);
    }

    /// <summary>加密页</summary>
    private void DrawSecurityPage()
    {
        EditorGUILayout.LabelField("AES 存档加密", EditorStyles.boldLabel);
        DrawFields("UseAES");

        if (!_config.UseAES)
        {
            EditorGUILayout.HelpBox("开发期建议关闭；发布前开启并配置密钥。", MessageType.Info);
            return;
        }

        DrawFields("Key", "AllowLegacySaveImport");
        if (System.Text.Encoding.UTF8.GetByteCount(_config.Key ?? "") != 32)
            EditorGUILayout.HelpBox("保存前请配置 32 个 UTF-8 字节的密钥。更换密钥将无法读取原密钥加密的存档。", MessageType.Error);
        if (_config.AllowLegacySaveImport)
        {
            DrawFields("IV");
            EditorGUILayout.HelpBox("当前允许导入未认证的旧加密档和明文档。迁移可信存档并重新保存后请关闭。", MessageType.Warning);
        }

        EditorGUILayout.Space(4);
        if (GUILayout.Button("生成随机密钥") && (string.IsNullOrEmpty(_config.Key) ||
            EditorUtility.DisplayDialog("更换存档密钥", "已有加密存档需要原密钥才能读取。确认已备份原密钥？", "更换", "取消")))
        {
            Undo.RecordObject(_config, "Generate save key");
            _config.GenerateRandomKey();
            EditorUtility.SetDirty(_config);
            AssetDatabase.SaveAssets();
        }
    }

    /// <summary>剧场页</summary>
    private void DrawTheaterPage()
    {
        EditorGUILayout.LabelField("剧场相机", EditorStyles.boldLabel);
        DrawFields("CustomSceneCameraPrefab");
    }

    /// <summary>UI 模板页：所有 Override_* 字段 + 模板创建按钮（复用 VNProjectConfigEditor 完整 UI）</summary>
    private void DrawUIPrefabsPage()
    {
        EditorGUILayout.LabelField("UI 模板覆写", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox(
            "留空 = 使用包内默认模板（无需任何配置）。\n" +
            "要自定义某个 UI，点击下方按钮从模板创建副本（位置自选）。",
            MessageType.None);

        // 复用自定义 Inspector 的"从模板创建"按钮（一致入口）
        if (GUILayout.Button("从模板创建自定义 UI…", GUILayout.Height(28)))
        {
            VNUIPrefabTemplateCreator.ShowTemplateMenu(_config);
        }
        EditorGUILayout.Space(4);

        // 全部 Override_* 字段：复用 Editor 的批量渲染（不重复硬编码）
        if (_editor != null)
        {
            var so = new SerializedObject(_config);
            so.Update();
            var iter = so.GetIterator();
            iter.NextVisible(true);
            while (iter.NextVisible(false))
            {
                if (!iter.name.StartsWith("Override_")) continue;
                EditorGUILayout.PropertyField(iter, true);
            }
            so.ApplyModifiedProperties();
        }
    }

    // ==================== 八、VFX 特效注册表 ====================

    /// <summary>
    /// VFX 页：滤镜注册表 + 粒子注册表（手动真源，唯一入口）。
    /// 【2026-10-23 减法重构】删除一切自动预填/自愈调度——本页只渲染列表，
    /// 内置条目由下方显式按钮恢复，其余全部由用户手动增删改。
    /// </summary>
    private void DrawVfxPage()
    {
        EditorGUILayout.LabelField("特效注册表（VFX Registry）", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox(
            "注册表是滤镜/粒子特效的<b>唯一入口</b>：只有列在这里的条目才能被命令使用。\n" +
            "· 滤镜条目：id + Shader（拖入即可用）。\n" +
            "· 粒子条目：id + Prefab（需挂 VN_Particle 组件）。\n" +
            "· 自定义条目经 filtercustom(id,…) / particlecustom(id,…) 使用；\n" +
            "  filter_vhs 等内置专用命令依赖同名注册表条目（删除后命令会警告\u201c未注册\u201d）。\n" +
            "· 注册表为空时点下方按钮恢复内置条目（唯一入口，绝不自动补填）。",
            MessageType.Info);

        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("恢复内置条目（7 滤镜 + rain/snow）", GUILayout.Width(240)))
            {
                VNVfxRegistryPrefiller.RestoreBuiltins(_config);
                EditorUtility.SetDirty(_config);
            }
        }

        EditorGUILayout.Space(6);
        DrawFilterRegistrySection();
        EditorGUILayout.Space(8);
        DrawParticleRegistrySection();
    }

    /// <summary>滤镜注册表列表：启用开关 + id + 显示名 + Shader + 默认时长 + 删除</summary>
    private void DrawFilterRegistrySection()
    {
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        EditorGUILayout.LabelField("滤镜注册表", EditorStyles.boldLabel);
        EditorGUILayout.LabelField("filter_vhs / filter_fisheye / …（内置专用）与 filtercustom(id,…) 均按本表解析 id。",
            EditorStyles.miniLabel);

        var so = new SerializedObject(_config);
        so.Update();
        var list = so.FindProperty("VFXFilterRegistry");
        if (list == null)
        {
            EditorGUILayout.EndVertical();
            return;
        }

        int deleteIndex = -1;
        for (int i = 0; i < list.arraySize; i++)
        {
            var item = list.GetArrayElementAtIndex(i);
            var idProp = item.FindPropertyRelative("Id");
            var nameProp = item.FindPropertyRelative("DisplayName");
            var shaderProp = item.FindPropertyRelative("Shader");
            var durationProp = item.FindPropertyRelative("DefaultDuration");
            var enabledProp = item.FindPropertyRelative("Enabled");

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.PropertyField(enabledProp, GUIContent.none, GUILayout.Width(18));
            EditorGUILayout.LabelField("id", EditorStyles.miniLabel, GUILayout.Width(20));
            EditorGUILayout.PropertyField(idProp, GUIContent.none, GUILayout.MinWidth(70));
            EditorGUILayout.LabelField("显示名", EditorStyles.miniLabel, GUILayout.Width(36));
            EditorGUILayout.PropertyField(nameProp, GUIContent.none, GUILayout.MinWidth(60));
            EditorGUILayout.LabelField("Shader", EditorStyles.miniLabel, GUILayout.Width(40));
            EditorGUILayout.PropertyField(shaderProp, GUIContent.none, GUILayout.MinWidth(120));
            EditorGUILayout.LabelField("时长", EditorStyles.miniLabel, GUILayout.Width(28));
            EditorGUILayout.PropertyField(durationProp, GUIContent.none, GUILayout.Width(44));
            if (GUILayout.Button("−", GUILayout.Width(24))) deleteIndex = i;
            EditorGUILayout.EndHorizontal();
        }

        if (deleteIndex >= 0)
        {
            string deletedId = list.GetArrayElementAtIndex(deleteIndex).FindPropertyRelative("Id")?.stringValue ?? "";
            list.DeleteArrayElementAtIndex(deleteIndex);
            so.ApplyModifiedProperties();
            EditorUtility.SetDirty(_config);
            if (!string.IsNullOrEmpty(deletedId))
                Debug.Log($"[VNovelizer] 已从 VFX 滤镜注册表删除条目 '{deletedId}'（对应命令将警告未注册）");
        }

        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("＋ 添加滤镜条目", GUILayout.Width(130)))
            {
                int n = list.arraySize;
                list.arraySize = n + 1;
                var item = list.GetArrayElementAtIndex(n);
                item.FindPropertyRelative("Id").stringValue = UniqueId(list, "filter_custom", n);
                item.FindPropertyRelative("DisplayName").stringValue = "";
                item.FindPropertyRelative("Shader").objectReferenceValue = null;
                item.FindPropertyRelative("DefaultDuration").floatValue = 0.5f;
                item.FindPropertyRelative("Enabled").boolValue = true;
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(_config);
            }
        }

        // 重复 id 校验提示
        DrawDuplicateIdWarning(list);

        so.ApplyModifiedProperties();
        EditorGUILayout.EndVertical();
    }

    /// <summary>粒子注册表列表：启用开关 + id + 显示名 + Prefab + 默认时长 + 删除 + 从模板创建</summary>
    private void DrawParticleRegistrySection()
    {
        EditorGUILayout.BeginVertical(EditorStyles.helpBox);
        EditorGUILayout.LabelField("粒子注册表", EditorStyles.boldLabel);
        EditorGUILayout.LabelField("particle_rain / particle_snow / particlecustom(id,…) 均按本表解析 id；unsetparticle 是唯一生命周期命令。",
            EditorStyles.miniLabel);

        var so = new SerializedObject(_config);
        so.Update();
        var list = so.FindProperty("VFXParticleRegistry");
        if (list == null)
        {
            EditorGUILayout.EndVertical();
            return;
        }

        int deleteIndex = -1;
        for (int i = 0; i < list.arraySize; i++)
        {
            var item = list.GetArrayElementAtIndex(i);
            var idProp = item.FindPropertyRelative("Id");
            var nameProp = item.FindPropertyRelative("DisplayName");
            var prefabProp = item.FindPropertyRelative("Prefab");
            var durationProp = item.FindPropertyRelative("DefaultDuration");
            var enabledProp = item.FindPropertyRelative("Enabled");

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.PropertyField(enabledProp, GUIContent.none, GUILayout.Width(18));
            EditorGUILayout.LabelField("id", EditorStyles.miniLabel, GUILayout.Width(20));
            EditorGUILayout.PropertyField(idProp, GUIContent.none, GUILayout.MinWidth(70));
            EditorGUILayout.LabelField("显示名", EditorStyles.miniLabel, GUILayout.Width(36));
            EditorGUILayout.PropertyField(nameProp, GUIContent.none, GUILayout.MinWidth(60));
            EditorGUILayout.LabelField("Prefab", EditorStyles.miniLabel, GUILayout.Width(42));
            EditorGUILayout.PropertyField(prefabProp, GUIContent.none, GUILayout.MinWidth(120));
            EditorGUILayout.LabelField("时长", EditorStyles.miniLabel, GUILayout.Width(28));
            EditorGUILayout.PropertyField(durationProp, GUIContent.none, GUILayout.Width(44));
            if (GUILayout.Button("−", GUILayout.Width(24))) deleteIndex = i;
            EditorGUILayout.EndHorizontal();
        }

        if (deleteIndex >= 0)
        {
            string deletedId = list.GetArrayElementAtIndex(deleteIndex).FindPropertyRelative("Id")?.stringValue ?? "";
            list.DeleteArrayElementAtIndex(deleteIndex);
            so.ApplyModifiedProperties();
            EditorUtility.SetDirty(_config);
            if (!string.IsNullOrEmpty(deletedId))
                Debug.Log($"[VNovelizer] 已从 VFX 粒子注册表删除条目 '{deletedId}'（对应命令将警告未注册）");
        }

        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("从模板创建粒子…", GUILayout.Width(150)))
                VNParticleTemplateCreator.ShowCreateMenu(_config);
            if (GUILayout.Button("＋ 添加粒子条目", GUILayout.Width(130)))
            {
                int n = list.arraySize;
                list.arraySize = n + 1;
                var item = list.GetArrayElementAtIndex(n);
                item.FindPropertyRelative("Id").stringValue = UniqueId(list, "particle_custom", n);
                item.FindPropertyRelative("DisplayName").stringValue = "";
                item.FindPropertyRelative("Prefab").objectReferenceValue = null;
                item.FindPropertyRelative("DefaultDuration").floatValue = 0.5f;
                item.FindPropertyRelative("Enabled").boolValue = true;
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(_config);
            }
        }

        DrawDuplicateIdWarning(list);

        so.ApplyModifiedProperties();
        EditorGUILayout.EndVertical();
    }

    /// <summary>注册表内 id 重复检测：有重复时黄条提示（运行时按 id 查找，重复条目语义模糊）</summary>
    private static void DrawDuplicateIdWarning(SerializedProperty list)
    {
        if (list == null) return;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicates = new List<string>();
        for (int i = 0; i < list.arraySize; i++)
        {
            string id = (list.GetArrayElementAtIndex(i).FindPropertyRelative("Id")?.stringValue ?? "").Trim();
            if (id.Length == 0) continue;
            if (!seen.Add(id) && !duplicates.Contains(id)) duplicates.Add(id);
        }
        if (duplicates.Count > 0)
            EditorGUILayout.HelpBox("id 重复：" + string.Join(", ", duplicates) + "（运行时按 id 查找，请保持唯一）", MessageType.Warning);
    }

    /// <summary>生成不与现有条目冲突的唯一 id（base + 递增序号）</summary>
    private static string UniqueId(SerializedProperty list, string baseId, int excludeIndex)
    {
        string candidate = baseId;
        int suffix = 1;
        while (true)
        {
            bool conflict = false;
            for (int i = 0; i < list.arraySize; i++)
            {
                if (i == excludeIndex) continue;
                string existing = list.GetArrayElementAtIndex(i).FindPropertyRelative("Id")?.stringValue ?? "";
                if (string.Equals(existing, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    conflict = true;
                    break;
                }
            }
            if (!conflict) return candidate;
            suffix++;
            candidate = baseId + "_" + suffix;
        }
    }

    /// <summary>通过 SerializedObject 按字段名渲染（保持只读与可编辑语义一致）</summary>
    private void DrawFields(params string[] fieldNames)
    {
        if (_editor == null) return;
        var so = new SerializedObject(_config);
        so.Update();
        foreach (var name in fieldNames)
        {
            var prop = so.FindProperty(name);
            if (prop == null) continue;

            // 【UI 修复】Alchemy 的 LabelText 不继承 Unity PropertyAttribute，PropertyField 不会应用它
            //（此前显示英文原始字段名如 "Source Locale"，易与 Unity Localization 设置页混淆）
            var label = GetFieldLabel(name);
            if (label != null)
                EditorGUILayout.PropertyField(prop, label, true);
            else
                EditorGUILayout.PropertyField(prop, true);
        }
        so.ApplyModifiedProperties();
    }

    /// <summary>读取字段的 Alchemy LabelText 特性文本作为显示名；无特性返回 null（用默认字段名）。</summary>
    private static GUIContent GetFieldLabel(string fieldName)
    {
        var field = typeof(VNProjectConfig).GetField(fieldName,
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.NonPublic);
        if (field == null) return null;

        foreach (var a in field.GetCustomAttributes(true))
        {
            if (a is Alchemy.Inspector.LabelTextAttribute lt && !string.IsNullOrEmpty(lt.Text))
                return new GUIContent(lt.Text);
        }
        return null;
    }

    // 旧版 ProjectConfig.cs 与 VNProjectConfig 类型名不一致，部分资产只保存了类型名。
    // 仅从设置页显式调用。保留资产 GUID、字段、换行和原始文件备份。
    internal static VNProjectConfig RepairLegacyConfig()
    {
        var loaded = AssetDatabase.LoadAssetAtPath<VNProjectConfig>(ConfigPath);
        if (loaded != null) return loaded;
        var original = File.ReadAllBytes(ConfigPath);
        var utf8 = new System.Text.UTF8Encoding(false, true);
        string yaml = utf8.GetString(original);
        const string missing = "  m_Script: {fileID: 0}";
        var lines = yaml.Replace("\r\n", "\n").Split('\n');
        if (!lines[0].TrimStart('\uFEFF').StartsWith("%YAML", StringComparison.Ordinal) ||
            lines.Count(l => l.StartsWith("--- ", StringComparison.Ordinal)) != 1 ||
            !lines.Contains("--- !u!114 &11400000") || !lines.Contains("MonoBehaviour:") ||
            !lines.Contains("  m_EditorClassIdentifier: VNovelizer.Runtime::VNProjectConfig") ||
            !lines.Contains(missing) || lines.Count(l => l.StartsWith("  m_Script:", StringComparison.Ordinal)) != 1)
            throw new InvalidDataException("此文件不符合旧版配置格式，已保持原样。请从版本库或备份检查配置。");

        var probe = ScriptableObject.CreateInstance<VNProjectConfig>();
        string reference;
        try
        {
            var script = MonoScript.FromScriptableObject(probe);
            if (script == null || script.GetClass() != typeof(VNProjectConfig) ||
                !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(script, out string guid, out long id))
                throw new InvalidOperationException("无法定位 VNProjectConfig 脚本。");
            reference = $"  m_Script: {{fileID: {id}, guid: {guid}, type: 3}}";
        }
        finally { UnityEngine.Object.DestroyImmediate(probe); }

        int index = yaml.IndexOf("\n" + missing, StringComparison.Ordinal) + 1;
        var bytes = utf8.GetBytes(yaml.Remove(index, missing.Length).Insert(index, reference));
        string temp = ConfigPath + "." + Guid.NewGuid().ToString("N") + ".tmp~";
        string backup = ConfigPath + "." + Guid.NewGuid().ToString("N") + ".bak~";
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (!File.ReadAllBytes(ConfigPath).SequenceEqual(original))
                throw new IOException("配置已由其他程序更改，请重新检查。");
            File.Replace(temp, ConfigPath, backup);
            Debug.Log($"[VNProjectSettings] 原配置已备份到 {backup}");
            try
            {
                AssetDatabase.ImportAsset(ConfigPath, ImportAssetOptions.ForceUpdate);
                loaded = AssetDatabase.LoadAssetAtPath<VNProjectConfig>(ConfigPath);
                if (loaded == null) throw new InvalidDataException("修复后仍无法加载项目配置。");
                return loaded;
            }
            catch
            {
                if (File.ReadAllBytes(ConfigPath).SequenceEqual(bytes))
                {
                    File.Copy(backup, ConfigPath, true);
                    AssetDatabase.ImportAsset(ConfigPath, ImportAssetOptions.ForceUpdate);
                }
                throw;
            }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    /// <summary>加载配置资产；不存在则创建（首次打开设置页 = 用户主动创建配置）</summary>
    internal static VNProjectConfig LoadOrCreateConfig()
    {
        VNProjectConfig.TryGetInstance(out var config);
        if (config != null) return config;

        string folder = "Assets/Resources";
        const string path = ConfigPath;
        // CreateAsset 会覆盖已有文件。旧版配置在脚本重载后可能存在但无法解析。
        if (File.Exists(path)) return null;
        if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder("Assets", "Resources");

        config = ScriptableObject.CreateInstance<VNProjectConfig>();
        AssetDatabase.CreateAsset(config, path);
        AssetDatabase.SaveAssets();
        Debug.Log("[VNProjectSettings] 已创建配置资产: " + path);

        // 顺带为剧本工作流填默认文件夹引用（文件夹存在时）
        var excelFolder = AssetDatabase.LoadAssetAtPath<DefaultAsset>(VNProjectPaths.ExcelFolder);
        var csvFolder = AssetDatabase.LoadAssetAtPath<DefaultAsset>(VNProjectPaths.ScriptsFolder);
        if (excelFolder != null) config.ExcelSourceFolder = excelFolder;
        if (csvFolder != null) config.CsvOutputFolder = csvFolder;

        // 【2026-10-23 减法重构】首次创建资产不再自动预填 VFX 注册表——
        // 内置条目由 VFX 设置页「恢复内置条目」按钮显式恢复。

        EditorUtility.SetDirty(config);
        AssetDatabase.SaveAssets();

        return config;
    }
}
