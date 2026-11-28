# VideoEnhancer 当前状态

更新日期：2026-11-28。交接快照，以源码、Git 和实际验证结果为准。

## 当前任务

用户先要求移植上游相关更新，2026-11-28 追加要求“提交 VE 相关的更改”。上游 v1.3.18 的适用源码及本状态文件同批提交，使用中文消息；仅本地提交，不推送、不改版本或公开发布。

- 实际目标为 FFmpegFreeUI-Ext-Plugins/VideoEnhancer，远程 SteveYu000/FFmpegFreeUI-Ext-Plugins；本次提交前 main 为 e1df0c4，fetch 后与 origin/main 一致。仓库另有 ab-av1 未提交修改，本次保留且不暂存。提交与工作区状态以 Git 查询为准。
- 比较基线为已移植的 83c5f1235c2bfbf43fe0f1fa4c01f03712d48e1b；2026-11-14 移植时锁定主线 0193a9b43afae75b5fd0b2fabb1e8e25bfc04de8，当时最新正式版 v1.3.18 的发行提交为 031c90975efee360d3667e9af7a6a4502a7584dc。
- 插件版本仍为 0.4.0，前后端及测试继续使用 .NET 11 / LakeUI 5.301 / SDK 2.5.0。本轮没有改依赖版本或 ab-av1。

## 已移植内容与边界

- 后端增量更新先下载并核验整条补丁链，核对每段清单版本，再用后续清单的目标 SHA-256 识别已被内嵌核心提前同步的文件；保留已确认的新内容，仍补齐缺失文件并逐段推进版本。未知文件、损坏归档和错误清单继续拒绝；失败保留已完成版本，修复包后可续接，取消与暂存清理仍有效。
- 这些功能走现有 BackendRequest / DLL 服务，不引入 CLI。Ext 只信任明确版本标记；上游按哨兵猜测旧后端版本及向前回溯的兼容分支不适用于当前 Ext 模型，没有引入旧组件迁移层。
- 恢复 NCNN RIFE 的显式 8bit 兼容补帧。输入主帧转为 RGB24 交给原生接口，补出的帧乘 257 转回 uint16；原始帧不量化，转场保留原帧，后续帧缓存始终使用 bytes。界面、参数总览和实际准备日志标明 8bit 兼容模式；默认仍为 CUDA / FP32，真实高位深补帧应选 CUDA 或 TensorRT。
- 恢复 NCNN 菜单映射及预设回显；Ext 没有总开关，因此 AI 全部关闭时也能先选择补帧后端。只放开补帧后端选择器，不恢复插件总开关。
- 两个 RVE 文件取自锁定主线，AST 与上游一致，仅补充许可/来源注释和去除行尾空格；其余 RGB48 核心仍采用 83c5f12，Ext 的中文 Engine 文件流修复继续保留。源码来源及教程已同步。
- 上游多次滚动背景修复尝试最终回退，净差异只有 Timer 间隔 16ms 改为 8ms。本轮仅移植这个最终差异，保留 LakeUI 5.301 的纯布局透明渲染策略，不把滚动残影标记为修复。
- 后端下载入口去重此前已实现。独立后端脚本仍遵守所有权边界，NCNN 兼容需要 2026.11.14.1 或更新的配套修订；没有覆盖用户安装目录或下载完整运行包。

## 验证结果

以下为 2026-11-14 的验证记录。2026-11-28 提交前重新计算源码快照，与已验证的 d90ccde20bd111b1877fea45841a1ed4d503b3ea1af6487bb792c0a484a7b713 一致；检查 diff 后提交，没有重跑 GPU、重打包或安装。

- locked restore 成功；首次 Release 构建成功、0 错误、3 条既有 WFO2000 警告（BackendServiceJob.Output / Error、测试 TestHost.ApiVersion）。最终增量构建 0 警告、0 错误，未屏蔽分析器。
- 新增 1.3.18 专项 33 个断言通过；完整 C# 回归 546 个断言通过、退出码 0，包含 UI/DPI、单 DLL 入口、原生预览、错误处理、媒体链、RTX、真实 Ext 宿主与其他插件组合。
- 首次完整回归曾在 partial 补丁场景失败，当时断言没有包含服务输出；补充错误诊断后重跑完整 546 项通过，补丁实现未改动。首次底层错误未取得，不能声称已定位或修复；再次出现时应查 full-diagnostics.log 及该场景的完整服务输出。
- RGB48 Python 回归 13/13 通过，包含 NCNN 字节桥和转场缓存、量化标尺，以及 CPU/CUDA FP32 全 65,536 码值往返；分段帧模块 7/7 通过。
- 实际执行 Ext 生成的 ONNX 普通、全模型分段、ONNX/最近邻混合计划均通过，保留 4,096 级样本。新增真实 NCNN 计划未通过：渲染后原生进程退出异常，见下节。不能将这组 3 成功 / 1 失败描述为全通过。
- NCNN 失败现场的输出仍可解码：64×64、50fps、仅视频 FFV1 / gbrp16le，共 3 帧；原始两帧逐值一致、保留 4,096 级，插入帧为 8bit 量化后提升至 uint16。这只证明帧桥输出，不能覆盖进程失败。
- 本地隔离安装/源码双包检查 248 个断言通过、退出码 0；两个移植 Python 文件的 AST 与固定上游源码一致，git diff --check 通过。
- DLL 与源码快照一致：172 个文件，d90ccde20bd111b1877fea45841a1ed4d503b3ea1af6487bb792c0a484a7b713。测试包在 .test-tools/upstream-20261114/packages/；不是新正式版，不上传覆盖线上 0.4.0。
- 本轮工具没有 Computer Use / node_repl 入口，未做真实窗口、连续滚动或 LakeUI 独立窗口复测；逻辑布局回归不等于视觉验收。

日志和上游固定源码位于忽略目录 .test-tools/upstream-20261114/。真实宿主为 6.5.0.1 / LakeUI 5.301 / .NET 11，路径 E:/DesktopPlus/Works/Code/FFmpegFreeUI-API-Extended-Edition/FFmpegFreeUI/bin/Release/net11.0-windows；使用 VIDEOENHANCER_TEST_HOST 指定。FFmpeg/FFprobe 通过 VIDEOENHANCER_TEST_FFMPEG / VIDEOENHANCER_TEST_FFPROBE 指向 C:/Apps/ffmpeg/。Python 使用用户已安装依赖，但 RVE 源码、生成视频及缓存均在隔离副本，不改用户模型或后端。

## 本轮实测限制：NCNN 原生绑定退出崩溃

本机 rife-ncnn-vulkan-python-tntwise 1.4.5 在真实 RIFE 渲染完成后以 0xC0000005（3221225477 / -1073741819）退出。独立最小进程仅 import 后正常退出；只调用 wrapped.get_gpu_count()，打印 GPU_COUNT 2 后退出即复现同样异常，不需要模型、帧转换或 Ext 处理链。直接单次推理能返回结果、显式删除对象后打印 AFTER_DELETE，但进程退出仍崩溃；调用 ncnn.destroy_gpu_instance() 也未解决。

因此已证实原生依赖在本机退出阶段有问题，但没有 C++ 崩溃栈，不能将根因直接归为驱动或某一析构函数。2026-11-14 核验时，PyPI 上该绑定最新版为 1.4.5。本轮不重编第三方绑定、不改驱动、不忽略非零退出码；NCNN 真实端到端验收仍未通过，可暂用 CUDA / TensorRT 补帧。native-*.log 和 native-evidence/ 保留复现与样本；可选真实模型测试需要 VIDEOENHANCER_TEST_NCNN_MODEL 与 VIDEOENHANCER_TEST_SCENE_MODEL，不会自动把此异常当作成功。

## 已发布版本

线上仍为 [VideoEnhancer Ext 0.4.0](https://github.com/SteveYu000/FFmpegFreeUI-Ext-Plugins/releases/tag/VideoEnhancer/v0.4.0)，发行代码 c106ddbecad9c53234f2526dfedaa2af2f45382e；标签未移动。该发行基于 .NET 10 / LakeUI 5.117，与当前源码不同。

上次正式发布证据在 .test-tools/release-0.4.0/。dist 中旧发布 ZIP 未覆盖；dist/videoenhancer.ext.3fui.dll 已由本轮构建更新，不能与旧发布源码 ZIP 混用。本次仅提交源码，未发布；现有 DLL 和测试包均为提交前的构建产物。

## 尚未解决的问题

### ONNX 图片超分显存不足

已证实：RealHatGAN-JP-Illustration-2x-fix1，输入 1500×1061，FP32，UpscaleTileSize=0 整帧推理时，ONNX Runtime 请求单个 9,905,897,472 字节（约 9.23 GiB）缓冲区失败；用户显卡为 RTX 5060、8 GB。报错发生在模型推理，FFmpeg 写命令的红字本身不是失败依据。

已建议分块 256，仍不足则 128。固定 FP32 ONNX 不会因勾选半精度自动变成 FP16。本轮没有实现自动 OOM 降级，也未复测该大模型成功；RGB48 与小模型验证不能把此问题标记为已修复。

### Rendering 后日志可见但无法复制

用户反馈：“复制当前视图”缺少 BACKEND: Rendering 之后日志，选中文字 Ctrl+C 也无法复制。截图显示后续 ONNX 异常。问题未定位，本轮未改宿主或插件复制实现。

此前检查：宿主复制读取控件 .Text；LakeUI 5.112 的 getter 与 AppendLine 使用同一行集合，尚无缓存未同步证据。ANSI、控制字符和粘贴目标影响均未证实；只读剪贴板检查未捕获目标日志。此前 Computer Use native pipe 不可用，未完成真实窗口复制测试，等待记事本对照结果。本次没有做日志复制的真实窗口复测。

## 后续工作

本轮源码移植、既有验证及 VE 相关改动提交已完成，本状态文件随同提交；后续推送或发布按用户要求进行。NCNN 原生依赖退出崩溃、真实滚动视觉效果及上述两项旧问题仍未解决；后续按用户要求继续，不将未通过项隐藏或标记完成。
