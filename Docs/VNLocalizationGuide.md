# 剧情与界面本地化

[回到首页](../README.md) · [示例剧本](ScriptGuide.md) · [运行时读取译文](VNAPIReference.md)

把剧本原文保留在 Excel，把译文交给对应语言的 CSV。Unity 使用两套字符串表集合，`VNLocalization` 保存剧情内容，`VNUI` 保存界面文案。不同章节通过键中的剧本名区分。

## 给 Station 加入英文

1. 在剧本管理器中转换 `Station.xlsx`，确认能从 `S02` 试玩。
2. 打开 **Edit → Project Settings → VNovelizer**，启用剧情本地化，将源语言设为 `zh-Hans`，目标语言填 `en`。多种目标语言用英文逗号分隔，例如 `en,ja`。
3. 点击 **导入本地化资源**。在 **Project Settings → Localization** 确认源语言和各个目标语言都有对应的 Locale。
4. 打开 **VNovelizer → 本地化 → 剧情本地化管理器**，选择 `Station`，点击缺失的语言生成模板。也可点 **补全缺失模板** 一次处理多个剧本。
5. 打开 `Assets/Localization/Translations/en/Station.csv`，保留 ID 和原文，只填写 `en` 列。若改过翻译表目录，以项目设置为准。
6. 保存为 UTF-8 CSV。返回 Unity，等待自动导入或点击 **立即导入翻译表**，检查导入结果。试玩时选用英文，回到 `S02` 核对正文和说话人。

示例摘录如下。请在生成的表里编辑相应行，保留其余条目。

```csv
ID,Text_Origin,en
Station.S02.speakername,小满,Xiaoman
Station.S02.text,你有没有听见，站台下面有人在敲门？,"Did you hear that? Someone is knocking under the platform."
Station.S03.command.choice.0.option.0,下车看看,Step off the train
Station.S03.command.choice.0.option.1,留在车上,Stay on board
```

## 翻译时保留什么

| 字段 | 维护方式 |
| --- | --- |
| `ID` | 由剧本名、行号和内容类型生成。请勿自行翻译或排序后重编 ID。 |
| `Text_Origin` | 源语言内容，用于比对剧本修改。需要改原文时回到剧本修改。 |
| `en` 等语言列 | 只填该语言的译文。保留换行、占位符和必要的 TMP 标签。 |
| 自定义列 | 可用来保留校对意见和负责人。列名必须非空且唯一，每行列数需与表头一致。 |

正文用 `剧本名.行ID.text`，说话人用 `剧本名.行ID.speakername`。同一行内同名命令的序号和选项序号都从 0 开始。确认段在行 ID 后多一层 `.confirm`。修改行 ID、调换选项或插入同名命令后，要按原文重新核对译文是否仍对应。

## 界面文字

每种语言的界面译表放在 `语言代码/UI.csv`。例如英文界面在 `en/UI.csv`，键名以 `ui.` 开头。按钮、存档确认和提示文案都可以在这里核对。

在支持本地化的命令参数里，也可以显式引用一个键。例如，先在 UI 表添加 `ui.station.ticket`，再写 `showprompt(@loc:ui.station.ticket,2)`。在 C# 中可用 `VNAPI.GetUiText("ui.station.ticket", "获得车票")` 提供缺失译文时的备用文字。

## 更新和交付

- **已有模板缺少新行**　“补全缺失模板”只处理缺失的整张表。核对剧本是否已重新转换，并在管理器里检查已有表的键。新增内容应保留原来的译文和校对列。
- **发现重复键**　同一键有不同内容时，模板生成会停止。用文件名和键定位两个版本，人工合并后再试。旧项目还要检查 `Station_en.csv` 和 `en/Station.csv` 是否同时存在。
- **取消批处理**　进度框取消后，后续剧本和语言都不会继续生成。已写出的 CSV 保留在磁盘上。选择暂不导入时，本批不会主动聚合部分结果，之后的全量导入仍会读取这些文件。
- **运行时仍是原文**　依次检查当前 Locale、键、第三列译文、最近一次导入结果和字体是否包含所需字符。打包后才出现问题时，核对目标平台的 Addressables 内容是否已重新构建。
- **交付翻译**　将手工维护的 CSV 纳入版本管理。`Assets/Localization/Generated` 下是生成结果，不要把它作为唯一的译文来源。
