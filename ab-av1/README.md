# FFmpegFreeUI Ext AB-AV1 插件

> [!Note]
> 当前源码面向 .NET 11 与 Ext Plugin API v2.7。插件通过宿主的主题控件工厂显示界面，无需单独安装或引用 LakeUI。旧版宿主请使用与其 API 版本匹配的插件。

这是个使用AB-AV1和FFmpeg作为后端，高度集成进3FUI编码面板的插件。
插件使用了AB-AV1的功能，计算目标VMAF或者xpsnr分数所需的最小crf值。

## 使用方法
打开“参数面板 → 质量”，即可在“控制方式”中看到“使用目标分数（ab-av1）”。

控制方式右侧的“样本编码”按钮也能在原生 CRF 等模式下使用。窄窗放不下时，宿主会把它移到下一行。点击后打开样本编码子页，点击“返回”可恢复原页面和导航选择。

## 原生集成方式

- `host.Ui.RegisterChoice` 在原生质量控制方式下拉框添加选项。选择后，插件收起原生质量参数名和质量值，显示评分指标和目标分数。切回原生控制方式时恢复原有字段。
- `host.ControlFactory` 创建主题控件、自适应布局、样本任务表格和右键菜单。`host.ParameterInsertions` 将样本按钮插入控制方式右侧，位置不可用时回退到质量页的参数插槽。
- `context.GetParameterPanel()` 提供 `CreateSubPage()` 和 `CapturePresetJson()`，每个参数窗口分别维护样本子页和当前未保存的预设。
- `IExtPluginUiContext.StateJson`：参数随 3FUI v6 预设保存和恢复，不使用插件自己的预设文件。
- `host.PresetOverview.RegisterRowProvider`：使用宿主的预设总览提供器，从宿主当前正在展示的完整预设快照读取插件私有状态。仅在 AB-AV1 模式启用时，参数面板、预设管理、任务参数查看和 Agent 读取预设才会由宿主统一追加同一组 AB-AV1 行；插件不再监听或改写原生文本框，也不输出启用/未启用状态。
- `host.Commands.RegisterStepProvider`：仅在原生命令模板预览中贡献 `ab-av1 crf-search` 步骤。编码器、编码预设、像素格式、解码输入参数和自定义编码参数均来自当前预设；未选择编码器时不生成 `--encoder`，也不回退或补全为 `libsvtav1`。实际任务仍由准备阶段处理器执行一次搜索，避免重复运行。
- `ext.preset.after-capture` 在插件模式下清除捕获快照的原生质量字段，避免旧的质量值进入命令行。评分指标和目标分数保存在插件私有状态中。
- `ext.task.before-prepare`：在任务准备阶段执行可取消的 ab-av1 搜索，并将 CRF 写回当前任务快照。
- `ReportProgress` / `ReportResult`：搜索过程、最终 CRF、所选 VMAF/XPSNR 分数、预测视频流大小和预测编码时长进入原生任务日志。

## 安装要求

- FFmpegFreeUI API Extended Edition，要求配套的 Ext Plugin API `2.7.0` 或更高版本，以及主题控件、参数面板子页和预设快照服务。
- Windows 10/11 和 .NET 11 Desktop Runtime。
- `ab-av1.exe`。分数容差需要 0.12.0 或更新版本。[ab-av1 0.12.0 发布说明](https://github.com/alexheretic/ab-av1/releases/tag/v0.12.0)
- 可供 ab-av1 调用、包含所选编码器及所用 VMAF/XPSNR 质量滤镜的 FFmpeg。
- 显式选择视频流 `0:v:0` 时还需要 `ffprobe`，用于在运行前确认实际输入恰好只有一条视频流。

安装目录：

```text
FFmpegFreeUI.exe
FFmpegFreeUI.Ext.PluginHost.dll
FFmpegFreeUI.Ext.PluginSdk.dll
Plugin\
├─ FFmpegFreeUI.Ext.AbAv1.3fui.dll
└─ ab-av1.exe
```

插件启动的子进程会依次从插件目录、FFmpegFreeUI 根目录和系统 `PATH` 查找 FFmpeg。不要把另一份 `FFmpegFreeUI.Ext.PluginSdk.dll` 放进 `Plugin` 目录。

如何安装插件：打开插件管理页，拖入插件或者打开插件目录放入。

## 卸载

关闭 FFmpegFreeUI 后，删除 `Plugin\FFmpegFreeUI.Ext.AbAv1.3fui.dll` 和 `Plugin\ab-av1.exe`。如果存在 `Plugin\.ab-av1-work`，一并删除该目录即可清理残留的临时文件。

## 使用

1. 在原生参数面板选择希望使用的 FFmpeg 视频编码器，设置编码预设、像素格式、编码器参数及最终输出的音频、字幕、附件和容器。
2. 在“质量 → 控制方式”选择“使用目标分数（ab-av1）”。
3. 在下方的“评分指标”中选择 VMAF 或 XPSNR，填写“目标分数”，再设置最小/最大 CRF、采样数量和单段时长。留空“分数容差”时使用后端默认容差，也可以启用“彻底搜索”。填入非负容差时，搜索可在测得分数高于目标且差值小于容差时提前结束。填 `0` 时关闭这项提前结束的条件。分数容差与彻底搜索二选一。
4. 像普通任务一样保存预设、添加文件并加入原生编码队列。
5. 可在“参数总览”或“预设管理”的选中预设预览中核对 AB-AV1 参数，并在右侧“命令行模板”核对完整搜索命令。
6. 启动队列。任务日志会先显示 CRF 搜索进度，成功后自动进入正式编码。

质量页和样本编码页的 VMAF 模型均可选择 `Auto`。ab-av1 0.12.0 根据分辨率选择 VMAF v1.0.16 的 1080p 或 4K 默认模型，帧率达到 50 fps 时使用 HFR 变体。新默认模型无法加载时回退到旧模型。仍可手动选择具体模型，以便使用相同模型比较评分。

## 样本编码

1. 在 3FUI 中选择视频编码器、编码预设、像素格式、解码参数及其他视频参数，然后在“质量”页点击“样本编码”。不需要另存或选择预设文件。
2. 选择 VMAF 或 XPSNR，填写要评估的 CRF、可选的采样数量及单段时长。首次进入时会使用原生质量值作为 CRF（原生值不可用时默认为 30），之后可在样本页独立调整，不会改写原生参数。
3. VMAF 模型默认选择 `Auto`，也可扫描内置模型、选择本地 JSON 或输入模型名称/路径。切换为 XPSNR 时隐藏模型设置。
4. 点击“添加媒体”或拖入文件，点击“开始”。“移除”紧邻“添加媒体”右侧；执行操作按“开始 → 暂停/恢复 → 停止 → 重置状态”排列。任务会显示所选指标分数、“预测大小（视频流）”和完整视频编码耗时；支持多选和右键复制任务命令。

## 参数映射

| FFmpegFreeUI 设置 | ab-av1 参数 |
|---|---|
| 指标 VMAF + 目标分数 | `--min-vmaf value` |
| 指标 XPSNR + 目标分数 | `--min-xpsnr value`；允许负数，不传 VMAF 模型 |
| 分数容差 | `--score-tolerance value`，包括 `0`。仅用于 CRF 搜索 |
| 彻底搜索 | `--thorough` |
| 非空的编码器名称 | 原样写入 `--encoder`；为空则整项省略 |
| 常规编码预设 | `--preset`；libaom/libvpx/rav1e 的具体 FFmpeg 参数由 ab-av1 映射 |
| AMF/Vulkan 的 3FUI 编码预设 | `--enc quality=value` |
| 像素格式 | 原样写入 `--pix-format` |
| profile、tune/usage、GPU、线程 | 每项一个 `--enc key=value` |
| 硬件解码、解码格式、解码线程和设备 | 每项一个 `--enc-input key=value` |
| `svtav1-params` 中的 `keyint` | `--keyint`，保留帧数或 `8s` 这类时长值 |
| `svtav1-params` 中的 `scd` | `--scd true/false`；SVT 的 `1/0` 只做等价布尔转换 |
| `svtav1-params` 中的 `preset` | `--preset`；若与结构化预设同时存在，按 3FUI 参数顺序使用后者 |
| `svtav1-params` 中的其他参数 | 按原顺序拆成多个 `--svt key=value`，名称和值不修正 |
| 进阶参数中的 `-preset` / `-pix_fmt` / `-vf` / `-filter:v` / 视频编码器别名 | 分别转为 `--preset` / `--pix-format` / `--vfilter` / `--encoder`，只输出最后有效值 |
| 其他编码器的进阶/自定义视频参数 | 每项一个 `--enc key=value`，不做编码器白名单修正 |
| 自定义视频滤镜 | `--vfilter` |

搜索命令不重复传入 ab-av1 自己掌控的 `crf`、`input-depth`、输入/覆盖标志和音频编码选项，否则 ab-av1 会在开始搜索前直接拒绝命令。这只影响搜索子进程：插件不会删除或改写 3FUI 保存的原预设，用户手写的冲突或错误值仍会原样进入最终 FFmpeg 命令并由用户负责。

搜索成功后，当前任务快照会进入单值质量模式并写入结果。质量参数名与 ab-av1 一致：NVENC 使用 `cq`，QSV 使用 `global_quality`，VAAPI 使用 `q`，Vulkan/rav1e/vvenc 使用 `qp`，`hevc_videotoolbox` 使用 `q:v`，其余编码器使用 `crf`。

## 构建

项目只引用 NuGet 包 `FFmpegFreeUI.Ext.PluginSdk` 的 `2.7.0` 版本，使用 `packages.lock.json` 锁定包内容。运行时 SDK 由宿主提供。若用本地开发包，请把与锁文件匹配的 `.nupkg` 所在目录作为 NuGet 源传给下面的还原命令，例如追加 `--source D:\NuGetFeed`。

执行：

```powershell
dotnet restore .\FFmpegFreeUI.Ext.AbAv1.vbproj --locked-mode
dotnet build .\FFmpegFreeUI.Ext.AbAv1.vbproj -c Release --no-restore
```

插件产物位于：

```text
dist\FFmpegFreeUI.Ext.AbAv1.3fui.dll
```

运行轻量契约测试：

```powershell
dotnet restore .\tests\FFmpegFreeUI.Ext.AbAv1.Tests.vbproj --locked-mode
dotnet run --project .\tests\FFmpegFreeUI.Ext.AbAv1.Tests.vbproj -c Release --no-restore
```

默认测试使用 SDK 控件替身。若要复测宿主的真实控件和自适应布局，请将环境变量 `AB_AV1_TEST_HOST` 指向包含 `FFmpegFreeUI.dll`、`FFmpegFreeUI.Ext.PluginHost.dll` 及其配套依赖的 v2.7 构建输出目录，再运行同一套测试。

切换开发包或升级 SDK 时，先核对包来源和版本，再用 `dotnet restore .\tests\FFmpegFreeUI.Ext.AbAv1.Tests.vbproj --force-evaluate` 更新并检查两个锁文件。

## 当前限制

- “流控制 → 视频流选择”仅填写一个 `0:v:0` 时，目标 CRF 搜索和样本编码会逐文件调用 ffprobe 检查视频流数量。确认恰好一条视频流后允许处理，音频、字幕等其他类型的流不影响该判断；最终编码仍保留原预设的流选择。多视频流、其他视频流选择、无法探测或探测结果无效时仍会拒绝执行，避免采样和正式编码选中不同的视频流。
- ab-av1 的 `--pix-format` 只接受其帮助中列出的格式。插件会原样传值。
- 3FUI 内置缩放、裁剪、帧率转换、插帧、降噪、锐化、字幕烧录、色彩转换、帧服务器、剪辑区间等尚未等价映射给 ab-av1；检测到这些设置时任务会在搜索前报错，避免采样处理链与最终编码不一致。
- 队列“停止”会通过取消令牌终止 ab-av1 及其 FFmpeg 子进程；Ext API 当前没有把原生“暂停/恢复”事件开放给准备阶段处理器，因此搜索阶段不响应暂停，进入正式编码后恢复原生暂停行为。

## 许可证

插件代码使用 MIT，详见 [LICENSE](./LICENSE)；随发布目录提供的 ab-av1 使用其上游 MIT 许可证，详见 [AB-AV1-LICENSE.txt](./AB-AV1-LICENSE.txt)。
