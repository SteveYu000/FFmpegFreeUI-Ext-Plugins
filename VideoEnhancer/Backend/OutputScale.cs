using System.Globalization;

namespace VideoEnhancer;

/// <summary>输出倍率独立于推理倍率；超分结果先落实尺寸，编码滤镜兜底最终尺寸。</summary>
internal static class OutputScale
{
    internal static double Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;
        if (double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var scale)
            && scale is >= 1 and <= 8) return scale;
        throw new ArgumentException("输出倍率应为 1–8");
    }

    internal static int Dimension(int length, double factor) =>
        checked((int)Math.Round(length * factor, MidpointRounding.AwayFromZero));

    internal static string Encoder(string encoder, int width, int height, double targetScale)
    {
        var args = WindowsArguments.Parse(encoder).ToList();
        Apply(args, width, height, targetScale);
        return WindowsArguments.Join(args);
    }

    internal static void Apply(List<string> encoder, int width, int height, double targetScale)
    {
        if (targetScale == 0) return;
        if (width <= 0 || height <= 0) throw new ArgumentException("无法探测输入尺寸，不能设置目标输出倍率");
        // 只处理视频参数，避免把元数据里的 -s 或 -vf 当成选项。
        var filterIndex = -1;
        for (var i = 0; i + 1 < encoder.Count; i++)
        {
            if (encoder[i] is "-s" or "-s:0" or "-s:v" or "-s:v:0" or "-s:V" or "-s:V:0")
            {
                encoder.RemoveRange(i--, 2);
                continue;
            }
            if (encoder[i] is "-vf" or "-filter" or "-filter:v" or "-filter:v:0" or "-filter:0" or "-filter:V" or "-filter:V:0") filterIndex = ++i;
        }
        var filter = $"scale={Dimension(width, targetScale)}:{Dimension(height, targetScale)}:flags=lanczos";
        if (filterIndex >= 0)
            encoder[filterIndex] += "," + filter;
        else
            encoder.AddRange(["-vf", filter]);
    }
}
