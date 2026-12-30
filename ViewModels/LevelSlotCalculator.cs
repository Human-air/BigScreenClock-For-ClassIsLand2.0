namespace EveningSelfStudyClock.ViewModels;

/// <summary>
/// 音量档位 → 索引/颜色的纯计算类（无 Avalonia 依赖，供单元测试源文件编译）。
/// 档位边界与 <see cref="NoiseDetection.NoiseLevelDisplay.ProgressOf"/> 的 20/40/60/80 一一对应：
/// 0-安静 / 1-良好 / 2-一般 / 3-吵闹 / 4-嘈杂。
/// 进度由进度段算出、档位由进度反推，两者必须恒等于检测器的分级（有单元测试锁死）。
/// </summary>
public static class LevelSlotCalculator
{
    /// <summary>由 0–100 进度反推档位索引。</summary>
    public static int SlotFromProgress(double progress) => progress switch
    {
        < 20 => 0,
        < 40 => 1,
        < 60 => 2,
        < 80 => 3,
        _ => 4
    };

    // 轨道和统计图共用。浅底的黄、黄绿需要比深底更深，才能看清条的终点。
    public static readonly uint[] SlotColors =
        { 0xFF65E891, 0xFFC0F572, 0xFFFFDE02, 0xFFFFAB53, 0xFFFF8080 };
    private static readonly uint[] SlotColorsLight =
        { 0xFF00632F, 0xFF435F00, 0xFF805400, 0xFF963B00, 0xFFA51422 };

    // 非当前档降低饱和度，保留不透明文字。直接降低透明度会让壁纸的颜色透进笔画。
    public static readonly uint[] SlotTextColorsDark =
        { 0xFFADE6BE, 0xFFD1E7A9, 0xFFF3DC98, 0xFFFFCE9E, 0xFFFFB3B3 };
    public static readonly uint[] SlotTextColorsLight =
        { 0xFF256139, 0xFF506129, 0xFF755B18, 0xFF85421C, 0xFF8D343C };

    public static uint[] SlotTextColors(bool light) => light ? SlotTextColorsLight : SlotTextColorsDark;

    /// <summary>当前档的文字、右侧状态和填充条使用同一色。</summary>
    public static uint ReachedColorOf(int slot, bool light) => (light ? SlotColorsLight : SlotColors)[slot];
}
