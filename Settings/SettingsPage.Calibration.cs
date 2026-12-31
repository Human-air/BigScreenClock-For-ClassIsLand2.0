using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using EveningSelfStudyClock.NoiseDetection;
using EveningSelfStudyClock.Services;

namespace EveningSelfStudyClock.Settings;

public partial class SettingsPage
{
    private CalibrationSession? Calibration => _clockViewModel?.Calibration;

    private void AttachCalibration()
    {
        if (Calibration is { } session)
        {
            session.Changed -= RefreshCalibration;
            session.Changed += RefreshCalibration;
        }
        NewBand.ItemsSource = NoiseLevelDisplay.SlotNames.Take(4).ToArray();
        RefreshCalibration();
    }

    private void DetachCalibration()
    {
        if (Calibration is { } session) session.Changed -= RefreshCalibration;
    }

    private void ToggleMarks(object? sender, RoutedEventArgs e)
    {
        if (Calibration is not { } session || IsRecordParamsLocked)
        {
            EnableMarks.IsChecked = false;
            return;
        }
        session.SetEnabled(EnableMarks.IsChecked == true);
    }

    private readonly TextBlock?[] _markReadings = new TextBlock?[4];

    private void RefreshCalibration()
    {
        if (Calibration is not { } session) return;
        EnableMarks.IsChecked = session.Enabled;
        ClearMarks.IsChecked = false;
        if (IsRecordParamsLocked)
        {
            MarkReview.IsExpanded = false;
            ManageMarks.IsChecked = false;
            MarkList.ItemsSource = null;
            MarkSummary.Children.Clear();
            Message("");
            return;
        }
        if (Category == "教室音量" && MarkReview.IsExpanded)
        {
            session.Load();
            MarkSource.Text = CurrentSceneName + "  ·  " + session.Input;
            var rows = session.Samples;
            var proposal = RoomCalibration.Estimate(rows, out var reason);
            MarkSummary.Children.Clear();
            void Line(int row, params string[] cells)
            {
                for (int i = 0; i < cells.Length; i++)
                {
                    var cell = new TextBlock { Text = cells[i], FontSize = 12, TextWrapping = TextWrapping.Wrap };
                    if (row > 0 && i == 3) _markReadings[row - 1] = cell;
                    Grid.SetColumn(cell, i);
                    Grid.SetRow(cell, row);
                    MarkSummary.Children.Add(cell);
                }
            }
            Line(0, "档位", "样本数", "均值", "当前值", "建议值");
            var current = RoomCalibration.Read(_settings).Values;
            var target = proposal?.Values;
            for (int i = 0; i < 4; i++)
            {
                var group = rows.Where(x => x.Band == i).ToArray();
                Line(i+1, NoiseLevelDisplay.SlotNames[i], group.Length.ToString(),
                    group.Length == 0 ? "—" : group.Average(x => x.Mean).ToString("F4"),
                    current[i].ToString("F4"), target?[i].ToString("F4") ?? "—");
            }
            MarkHint.Text = proposal == null ? reason :
                "安静取样本均值，其余阈值取相邻两档均值的中点。嘈杂由吵闹阈值推算。确认后才会调整当前场景。";
            ApplyMarks.IsEnabled = proposal != null;
            MarkList.ItemsSource = rows.Select((x, i) =>
                $"{i+1}　{NoiseLevelDisplay.SlotNames[x.Band]}　{x.Mean:F4}　{x.Seconds:0.#} 秒").Reverse().ToArray();
            MarkList.SelectedIndex = rows.Count == 0 ? -1 : 0;
            NewBand.SelectedIndex = -1;
            RelabelMark.IsEnabled = RemoveMark.IsEnabled = ClearMarks.IsEnabled = rows.Count > 0;
        }
        Message(session.Error ?? "");
    }

    private void ApplyMarks_Click(object? sender, RoutedEventArgs e)
    {
        if (IsRecordParamsLocked || Calibration is not { } session ||
            RoomCalibration.Estimate(session.Samples, out _) is not { } proposal) return;
        ChangeVolume(proposal);
        RefreshCalibration();
        Message("已应用建议阈值。可在下方撤销本次调整。");
    }

    private void RelabelMark_Click(object? sender, RoutedEventArgs e)
    {
        if (NewBand.SelectedIndex < 0) { Message("请先选择新档位。"); return; }
        EditMark(NewBand.SelectedIndex);
    }

    private void RemoveMark_Click(object? sender, RoutedEventArgs e) => EditMark(null);

    private void EditMark(int? band)
    {
        if (IsRecordParamsLocked || Calibration is not { } session || MarkList.SelectedIndex < 0) return;
        session.Edit(session.Samples.Count - 1 - MarkList.SelectedIndex, band);
    }

    private void ClearMarks_Click(object? sender, RoutedEventArgs e)
    {
        if (!IsRecordParamsLocked && ClearMarks.IsChecked == true) Calibration?.Clear();
    }

    private void Message(string text)
    {
        CalibrationMessage.Text = text;
        CalibrationMessage.IsVisible = text.Length != 0;
    }

    private void ReadStatistics(object? sender, RoutedEventArgs e)
    {
        StatisticsText.IsVisible = !StatisticsText.IsVisible;
        if (!StatisticsText.IsVisible) { SettingsBands.IsVisible = false; return; }
        if (_clockViewModel?.Statistics is { } stats)
        {
            StatisticsText.Text = (_clockViewModel.IsPreviousLesson ? "上次记录　" : "本节课　") + stats.Summary;
            SettingsBands.Update(stats);
            SettingsBands.IsVisible = true;
        }
        else
        {
            SettingsBands.IsVisible = false;
            StatisticsText.Text = "暂无课堂记录。进入有课的时段后开始统计。";
        }
    }
}
