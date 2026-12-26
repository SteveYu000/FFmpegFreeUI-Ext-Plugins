# VideoEnhancer 当前状态

更新日期为 2026-12-26。交接时以源码、Git 和实际验证结果为准。

## 当前任务

- 已修复实时预览下拉框、模型导入按钮和 6.6.16 分段视频探测，尚未提交。网格按 32 逻辑像素居中布局，分段窗口及动态行在挂载后确定设备像素尺寸。工具解析优先保留显式覆盖，并使用宿主主要编码任务与媒体信息的版本分配，旧工作目录及其他可选宿主成员缺失时安全回退。
- 已修复 AI 参数开关联动与 LakeUI 背景传递，尚未提交。分段编辑入口跟随分段超分开关，单文件参数跟随该文件开关。模型转换仍独立于视频增强。
- 待在高 DPI、启用自定义壁纸的实际宿主窗口复核预览圆角、导入按钮、导航、列表分组、空闲预览、禁用复选框和滚动效果。本轮未获得窗口截图，控件状态和宿主命令测试不能替代目检。

## 当前实现

- （2026-12-22 未发布本地改动）已升级至 `LakeUI 5.603.0`（最低要求 5.603+，`.NET 11` + Ext SDK `2.5.0`，前后端版本提升至 `1.0.0`），并全面对齐 3FUI 6.6.12 官方界面风格，不再兼容 LakeUI 5.603 以下版本：
  - `DpiLayoutPanel` / `ModernGridPanel` / `ModernHorizontalPanel` 与各页面手动布局已适配 LakeUI 5.603 `DeviceLayout` 与 `GlobalOptions.UIScale`（`ModernNumericUpDown` 改为 `Double`）；
  - 统一 `10px` 圆角、`32px` 控件高、`42px` 行高、`20px` 页面边距、`10px` 间距、中性半透明灰按钮（移除渐变与实心蓝/红填充）、毛玻璃下拉/右键菜单、透明二级导航与 `AllowSmoothScroll`；
  - 全部 8 处 `BooleanSwitch` 替换为 `ModernCheckBox`（5px 圆角，`OliveDrab` / `CornflowerBlue` / `Goldenrod`），下拉与文本框采用内嵌橙色 `PrefixText`（`PrefixGap = 10`）；
  - 全部 `<font color=...>` 替换为 `<span style="color:...">` 以兼容 3FUI `界面主题_v6` 浅色/毛玻璃主题转换；`ShowHomeTaskDetails` 改为 LakeUI `ModernTextBox`。
- Ext API 2.6 宿主从合并 DLL 的 `plugin-metadata.json` 读取插件详情。作者显示 maxzrb（原版）、SteveYu000（Ext 版）及其他贡献者。项目主页、问题反馈和下载地址使用 Ext 插件仓库首页、仓库 Issues 及筛选后的 VideoEnhancer 发布列表。
- RGB48 预览按需转换，CUDA 使用异步回读，FFmpeg 写帧队列容量按输出帧大小限制。Ext 管理的后端同步核心和配套入口，独立后端使用其配套脚本。
- TensorRT 缓存命中时，同一个 Python 进程读取设备和运行时信息并校验 Engine。处理链向宿主交付 FFV1 / MKV 中间视频，最终编码器、音频、字幕和其他流由宿主预设处理。
- 同一安装的推理与模型转换持有使用锁，更新持有独占锁。占用可重试，本地文件确实冲突时提供完整修复包。结束便携 Python 前需显式确认，并再次核实安装路径、进程身份、父进程和活动子进程。
- 管理服务发现中断事务时，在独占锁下恢复旧文件和版本标记，并清理半安装的新增文件。模型清单继续返回纯 JSON。显式更新在启动补丁下载前报告回滚进度。

## 验证结果

- 2026-12-26 锁定还原及 Release 重建通过，0 错误、2 个既有 WFO2000 警告。LakeUI 5.603.0 下通过 1058 个断言。带句柄的测试覆盖模拟 DPI 与 UIScale 各 100% 至 200% 的 25 种组合。独立分段窗口测试用模拟准备列表和真实 FFprobe 验证切换精确帧、添加断点及背景恢复。此前原生依赖通过 18 项，分发通过 252 个断言。Python 通过 25 项，依赖隔离推理环境、ONNX 或 GPU 的 35 项跳过。
- 本机 Ext 6.6.16-ext.1+v2.6 宿主集成通过 1083 个断言，覆盖版本分配、实际探测、分段编码与预览。测试构建使用 LakeUI 5.606.0，运行前将宿主输出目录的 Ext SDK 2.6 DLL 复制到隔离的测试输出目录。插件仍按 LakeUI 5.603.0 和 SDK 2.5 编译。测试构建有既有 WFO2000 警告，覆盖 LakeUI 版本时另有 NU1608。

- （2026-12-22 未发布本地改动）前后端版本已提升至 `1.0.0`（`1.0.0.0`）；锁定还原（`--locked-mode`）通过，`VideoEnhancer.slnx` Release 构建成功（0 错误、2 个既有 WFO2000 警告），`VideoEnhancer.Tests.csproj` Release 全量通过 **574 个断言**（含新增的 `ModernCheckBox`、橙色 `PrefixText`、无 `<font>` 残留及 `GlobalOptions.UIScale=1.25` 布局无重叠断言）。尚未在真实 3FUI 6.6.12 窗口中人工目检深/浅色与毛玻璃视觉效果。
- 0.5.0 锁定依赖还原和 Release 构建成功，前后端程序集版本均为 0.5.0.0。更新中断恢复的后端专项此前通过 58 个断言。
- 0.5.0 在 Ext 6.6.6.1 和 LakeUI 5.502 上通过 581 个回归断言，覆盖合并 DLL 入口、作者和三条链接、命令生成及其他插件的字幕输入。测试依赖覆盖产生 NU1608，构建中还有既有 WFO2000 警告。本地安装 ZIP 与源码 ZIP 通过 251 个分发断言。
- Python 的 RGB48、顺序渲染、倍率和分段帧回归合计 36 项通过。实际普通 ONNX 超分、全模型分段和 ONNX 混合分段均保留样本的 4,096 个不同码值。真实 NCNN 计划用例本轮跳过。
- 本机 GPU 校验通过中文路径下的有效 TensorRT Engine，并拒绝损坏文件和超出 profile 的尺寸。占用验证覆盖活动父进程的拒绝路径，以及对隔离的同安装孤立进程显式确认后结束。
- 0.5.0 正式双包、SHA-256 文件与 GitHub 核验记录见 `.test-tools/release-0.5.0/`，上游移植的日志和隔离后端资料见 `.test-tools/upstream-20261206/`。

真实宿主通过 `VIDEOENHANCER_TEST_HOST` 指定输出目录，测试项目通过 `VideoEnhancerTestLakeUiVersion` 使用配套 LakeUI。媒体测试通过 `VIDEOENHANCER_TEST_FFMPEG` 和 `VIDEOENHANCER_TEST_FFPROBE` 指定工具路径，Python 推理使用隔离后端。

## 已发布版本

当前正式版为 VideoEnhancer Ext 0.5.0，于 2026-12-06 公开发布。标签 `VideoEnhancer/v0.5.0` 指向源码提交 `a0da8d2f66aeabadd84efb4169dc577cc1aa80ad`。发布正文、安装 ZIP、源码 ZIP 和各自的 SHA-256 校验均已通过远程核验。[发行记录](https://github.com/SteveYu000/FFmpegFreeUI-Ext-Plugins/releases/tag/VideoEnhancer/v0.5.0)

## 尚未解决的问题

- NCNN RIFE 在本机使用 rife-ncnn-vulkan-python-tntwise 1.4.5 时，渲染后曾以 0xC0000005 退出。独立进程调用 `wrapped.get_gpu_count()` 后退出也可复现。复现与样本位于 `.test-tools/upstream-20261114/`。
- RealHatGAN-JP-Illustration-2x-fix1 在 1500×1061、FP32、整帧推理时请求约 9.23 GiB 的单个缓冲区，在 8 GB 显卡上分配失败。可调小分块尺寸，尚无该大模型复测结果。
- TensorRT 中文路径的 Engine 读取已验证。转换器通过 TorchScript 文件接口直接保存含中文文件名的 Engine 仍报错，本轮用英文名构建后复制到中文路径验证读取。
- 日志中 `BACKEND: Rendering` 之后的内容可见但无法复制，原因未定位。滚动残影和日志复制待真实窗口复测。
