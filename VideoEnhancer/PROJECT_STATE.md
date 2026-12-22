# VideoEnhancer 当前状态

更新日期为 2026-12-06。交接时以源码、Git 和实际验证结果为准。

## 当前任务

- 目标为 FFmpegFreeUI-Ext-Plugins/VideoEnhancer。以已移植的上游 v1.3.18 提交 0193a9b43afae75b5fd0b2fabb1e8e25bfc04de8 为基线，移植 v1.3.19 和 v1.3.20 中适用于 Ext 的改动。比较终点为 66cd9216eb93332550994b74caaac3a362a9b295。
- 更新中断后的输出修正与回归已补齐。VideoEnhancer Ext 0.5.0 已按用户确认的正文公开发布，构建使用 .NET 11、LakeUI 5.301 和 Ext SDK 2.5.0。

## 当前实现

- （2026-12-22 未发布本地改动）已升级至 `LakeUI 5.603.0`（最低要求 5.603+，`.NET 11` + Ext SDK `2.5.0`，前后端版本提升至 `1.0.0`），并全面对齐 3FUI 6.6.12 官方界面风格，不再兼容 LakeUI 5.603 以下版本：
  - `DpiLayoutPanel` / `ModernGridPanel` / `ModernHorizontalPanel` 与各页面手动布局已适配 LakeUI 5.603 `DeviceLayout` 与 `GlobalOptions.UIScale`（`ModernNumericUpDown` 改为 `Double`）；
  - 统一 `10px` 圆角、`32px` 控件高、`42px` 行高、`20px` 页面边距、`10px` 间距、中性半透明灰按钮（移除渐变与实心蓝/红填充）、毛玻璃下拉/右键菜单、二级导航色 `RGB(36,36,36)` 与 `AllowSmoothScroll`；
  - 全部 8 处 `BooleanSwitch` 替换为 `ModernCheckBox`（5px 圆角，`OliveDrab` / `CornflowerBlue` / `Goldenrod`），下拉与文本框采用内嵌橙色 `PrefixText`（`PrefixGap = 10`）；
  - 全部 `<font color=...>` 替换为 `<span style="color:...">` 以兼容 3FUI `界面主题_v6` 浅色/毛玻璃主题转换；`ShowHomeTaskDetails` 改为 LakeUI `ModernTextBox`。
- Ext API 2.6 宿主从合并 DLL 的 `plugin-metadata.json` 读取插件详情。作者显示 maxzrb（原版）、SteveYu000（Ext 版）及其他贡献者。项目主页、问题反馈和下载地址使用 Ext 插件仓库首页、仓库 Issues 及筛选后的 VideoEnhancer 发布列表。
- RGB48 预览按需转换，CUDA 使用异步回读，FFmpeg 写帧队列容量按输出帧大小限制。Ext 管理的后端同步核心和配套入口，独立后端使用其配套脚本。
- TensorRT 缓存命中时，同一个 Python 进程读取设备和运行时信息并校验 Engine。处理链向宿主交付 FFV1 / MKV 中间视频，最终编码器、音频、字幕和其他流由宿主预设处理。
- 同一安装的推理与模型转换持有使用锁，更新持有独占锁。占用可重试，本地文件确实冲突时提供完整修复包。结束便携 Python 前需显式确认，并再次核实安装路径、进程身份、父进程和活动子进程。
- 管理服务发现中断事务时，在独占锁下恢复旧文件和版本标记，并清理半安装的新增文件。模型清单继续返回纯 JSON。显式更新在启动补丁下载前报告回滚进度。

## 验证结果

- （2026-12-22 未发布本地改动）前后端版本已提升至 `1.0.0`（`1.0.0.0`）；锁定还原（`--locked-mode`）通过，`VideoEnhancer.slnx` Release 构建成功（0 错误、2 个既有 WFO2000 警告），`VideoEnhancer.Tests.csproj` Release 全量通过 **574 个断言**（含新增的 `ModernCheckBox`、橙色 `PrefixText`、无 `<font>` 残留及 `GlobalOptions.UIScale=1.25` 布局无重叠断言）。尚未在真实 3FUI 6.6.12 窗口中人工目检深/浅色与毛玻璃视觉效果。
- 0.5.0 锁定依赖还原和 Release 构建成功，前后端程序集版本均为 0.5.0.0。更新中断恢复的后端专项此前通过 58 个断言。
- 0.5.0 在 Ext 6.6.6.1 和 LakeUI 5.502 上通过 581 个回归断言，覆盖合并 DLL 入口、作者和三条链接、命令生成及其他插件的字幕输入。测试依赖覆盖产生 NU1608，构建中还有既有 WFO2000 警告。本地安装 ZIP 与源码 ZIP 通过 251 个分发断言。
- Python 的 RGB48、顺序渲染、倍率和分段帧回归合计 36 项通过。实际普通 ONNX 超分、全模型分段和 ONNX 混合分段均保留样本的 4,096 个不同码值。真实 NCNN 计划用例本轮跳过。
- 本机 GPU 校验通过中文路径下的有效 TensorRT Engine，并拒绝损坏文件和超出 profile 的尺寸。占用验证覆盖活动父进程的拒绝路径，以及对隔离的同安装孤立进程显式确认后结束。
- 当前本地 DLL 与 175 个源文件的快照一致。快照为 e1ab9ae10448baabf79727a55d68d2bb41edf86f320f4a2963db02b7e3203dbc。0.5.0 正式双包、SHA-256 文件与 GitHub 核验记录见 `.test-tools/release-0.5.0/`，上游移植的日志和隔离后端资料见 `.test-tools/upstream-20261206/`。

真实宿主通过 `VIDEOENHANCER_TEST_HOST` 指定输出目录，测试项目通过 `VideoEnhancerTestLakeUiVersion` 使用配套 LakeUI。媒体测试通过 `VIDEOENHANCER_TEST_FFMPEG` 和 `VIDEOENHANCER_TEST_FFPROBE` 指定工具路径，Python 推理使用隔离后端。

## 已发布版本

当前正式版为 VideoEnhancer Ext 0.5.0，于 2026-12-06 公开发布。标签 `VideoEnhancer/v0.5.0` 指向源码提交 `a0da8d2f66aeabadd84efb4169dc577cc1aa80ad`。发布正文、安装 ZIP、源码 ZIP 和各自的 SHA-256 校验均已通过远程核验。[发行记录](https://github.com/SteveYu000/FFmpegFreeUI-Ext-Plugins/releases/tag/VideoEnhancer/v0.5.0)

## 尚未解决的问题

- NCNN RIFE 在本机使用 rife-ncnn-vulkan-python-tntwise 1.4.5 时，渲染后曾以 0xC0000005 退出。独立进程调用 `wrapped.get_gpu_count()` 后退出也可复现。复现与样本位于 `.test-tools/upstream-20261114/`。
- RealHatGAN-JP-Illustration-2x-fix1 在 1500×1061、FP32、整帧推理时请求约 9.23 GiB 的单个缓冲区，在 8 GB 显卡上分配失败。可调小分块尺寸，尚无该大模型复测结果。
- TensorRT 中文路径的 Engine 读取已验证。转换器通过 TorchScript 文件接口直接保存含中文文件名的 Engine 仍报错，本轮用英文名构建后复制到中文路径验证读取。
- 日志中 `BACKEND: Rendering` 之后的内容可见但无法复制，原因未定位。滚动残影和日志复制待真实窗口复测。
