using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.Globalization;

namespace YTMusic.App;

/// <summary>
/// 설정 › 소리의 이퀄라이저·필터 (Mac SoundSettings.swift).
/// - 이퀄라이저: 켜기, 프리셋 22개 + 내 프리셋(저장·삭제), 프리앰프 + 10밴드(32Hz~16kHz, −12~+12dB, 0.5dB 단위, 두 번 누르면 0).
///   슬라이더를 움직이면 "직접 조절"이 된다.
/// - 필터: 공간 · 질감 · 분위기 무리의 타일(아이콘), 세기 슬라이더.
/// - 소리 처리 상태: 꺼짐 / 켜짐 / 곡을 틀면 켜져요 / 원래 소리로 돌렸어요(다시 시도).
/// 값은 모두 AppSettings에 쓰고, 플레이어가 그걸 보고 페이지의 처리 그래프를 맞춘다.
/// </summary>
public sealed partial class SettingsWindow
{
    private readonly ToggleSwitch _eqOn = NewSwitch("이퀄라이저");
    private readonly ComboBox _presetBox = new() { MinWidth = 200 };
    private readonly Slider[] _bandSliders = new Slider[11];
    private readonly TextBlock[] _bandValues = new TextBlock[11];
    private readonly Button _savePreset = new() { Content = "내 프리셋으로 저장…" };
    private readonly Button _deletePreset = new() { Content = "이 프리셋 삭제" };
    private readonly Dictionary<string, Button> _effectTiles = [];
    private readonly Slider _amount = NewSlider(0, 100, 5, 20);
    private readonly TextBlock _amountText = ValueText(44);
    private readonly TextBlock _effectNote = Footnote("");
    private readonly TextBlock _audioStatus = Ui.Text("", 13, FontWeights.Normal, Theme.TextSecondary, maxLines: 3);
    private readonly Button _retryAudio = new() { Content = "다시 시도" };
    private string _presetItemsKey = "";
    private string? _shownAudioState;

    // MARK: 이퀄라이저

    private UIElement BuildEqualizer()
    {
        _eqOn.Toggled += (_, _) =>
        {
            if (_syncing || _eqOn.IsOn == AppSettings.EqEnabled) return;
            AppSettings.EqEnabled = _eqOn.IsOn;
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_presetBox, "이퀄라이저 프리셋");
        _presetBox.SelectionChanged += (_, _) =>
        {
            if (_syncing || _presetBox.SelectedItem is not ComboBoxItem { Tag: string id } || id == "custom") return;
            if (Equalizer.AllPresets().FirstOrDefault(p => p.Id == id) is { } preset) Equalizer.Apply(preset);
        };

        // 프리앰프 + 10밴드: 세로 슬라이더
        var bands = new Grid { ColumnSpacing = 2, Padding = new Thickness(12, 8, 12, 12) };
        for (var i = 0; i < 11; i++)
        {
            bands.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var index = i;
            var label = i == 0 ? "프리앰프" : Equalizer.BandLabels[i - 1];
            var slider = new Slider
            {
                Orientation = Orientation.Vertical,
                Minimum = -Equalizer.Range,
                Maximum = Equalizer.Range,
                StepFrequency = 0.5,
                SmallChange = 0.5,
                LargeChange = 3,
                Height = 150,
                HorizontalAlignment = HorizontalAlignment.Center,
                IsThumbToolTipEnabled = false,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, i == 0 ? "프리앰프" : $"{label}Hz");
            ToolTipService.SetToolTip(slider, "두 번 누르면 0dB");
            slider.ValueChanged += (_, e) =>
            {
                _bandValues[index].Text = Db(e.NewValue);
                if (!_syncing) SetBand(index, e.NewValue);
            };
            slider.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler((_, _) => slider.Value = 0), true);
            var value = Ui.Text("0", 11, FontWeights.Medium, Theme.TextSecondary);
            value.HorizontalAlignment = HorizontalAlignment.Center;
            var name = Ui.Text(label, 11, FontWeights.Normal, i == 0 ? Theme.TextSecondary : Theme.TextTertiary);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            var column = new StackPanel { Spacing = 6, Children = { value, slider, name } };
            if (i == 0) column.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(column, i);
            bands.Children.Add(column);
            _bandSliders[i] = slider;
            _bandValues[i] = value;
        }

        _savePreset.Click += (_, _) => _ = SavePresetAsync();
        _deletePreset.Click += (_, _) => DeletePreset();
        var presetButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _savePreset, _deletePreset } };

        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        title.Children.Add(Ui.Icon(Glyph.Equalizer, 13.5, Theme.TextSecondary));
        title.Children.Add(Label("이퀄라이저"));
        return Section("이퀄라이저", Card(
                Row(title, _eqOn),
                Row(Label("프리셋"), _presetBox),
                bands,
                Row(Label("내 프리셋"), presetButtons)),
            Footnote("켜면 노래 소리를 앱 안에서 바꿔요. 평탄이고 필터도 없으면 아무것도 하지 않아요. 슬라이더를 두 번 누르면 0dB로 돌아가요."));
    }

    private static string Db(double value) =>
        Math.Abs(value) < 0.05 ? "0" : (value > 0 ? "+" : "−") + Math.Abs(value).ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>슬라이더 하나를 움직였을 때: 그 값만 바꾸고 "직접 조절"로, EQ는 켠다</summary>
    private void SetBand(int index, double value)
    {
        value = Math.Round(value * 2) / 2;
        if (index == 0)
        {
            if (Math.Abs(AppSettings.EqPreamp - value) < 0.01) return;
            AppSettings.EqPreamp = value;
        }
        else
        {
            var gains = Equalizer.CurrentGains;
            if (Math.Abs(gains[index - 1] - value) < 0.01) return;
            gains[index - 1] = value;
            AppSettings.EqGains = Equalizer.FormatGains(gains);
        }
        AppSettings.EqPreset = "custom";
        if (!AppSettings.EqEnabled) AppSettings.EqEnabled = true;
    }

    private async Task SavePresetAsync()
    {
        if (_dialogOpen || _root.XamlRoot == null) return;
        var name = new TextBox { PlaceholderText = "예: 출근길 이어폰", MaxLength = 40 };
        var dialog = new ContentDialog
        {
            XamlRoot = _root.XamlRoot,
            Title = "내 프리셋으로 저장",
            Content = name,
            PrimaryButtonText = "저장",
            CloseButtonText = "취소",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = ElementTheme.Dark,
        };
        _dialogOpen = true;
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        }
        finally
        {
            _dialogOpen = false;
        }
        var title = name.Text.Trim();
        if (title.Length == 0) title = $"내 프리셋 {Equalizer.UserPresets().Count + 1}";
        var preset = new EqPreset("user." + Guid.NewGuid().ToString("N")[..8], title, Equalizer.CurrentGains, AppSettings.EqPreamp);
        Equalizer.SaveUserPresets(Equalizer.UserPresets().Append(preset));
        AppSettings.EqPreset = preset.Id;
    }

    private void DeletePreset()
    {
        var id = AppSettings.EqPreset;
        if (!id.StartsWith("user.", StringComparison.Ordinal)) return;
        Equalizer.SaveUserPresets(Equalizer.UserPresets().Where(p => p.Id != id));
        AppSettings.EqPreset = "custom";
    }

    /// <summary>프리셋 목록: 기본 22개, (있으면) 구분 줄과 내 프리셋, 슬라이더를 움직였으면 맨 끝에 "직접 조절"</summary>
    private void RefreshPresetItems()
    {
        var user = Equalizer.UserPresets();
        var selected = AppSettings.EqPreset;
        var key = string.Join("|", user.Select(p => p.Id + p.Name)) + "|" + (selected == "custom");
        if (key != _presetItemsKey)
        {
            _presetItemsKey = key;
            _presetBox.Items.Clear();
            foreach (var preset in Equalizer.BuiltIns) _presetBox.Items.Add(new ComboBoxItem { Content = preset.Name, Tag = preset.Id });
            if (user.Count > 0)
            {
                _presetBox.Items.Add(new ComboBoxItem { Content = "— 내 프리셋 —", IsEnabled = false });
                foreach (var preset in user) _presetBox.Items.Add(new ComboBoxItem { Content = preset.Name, Tag = preset.Id });
            }
            if (selected == "custom") _presetBox.Items.Add(new ComboBoxItem { Content = "직접 조절", Tag = "custom" });
        }
        var item = _presetBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag as string == selected);
        if (!ReferenceEquals(_presetBox.SelectedItem, item)) _presetBox.SelectedItem = item;
        _deletePreset.IsEnabled = selected.StartsWith("user.", StringComparison.Ordinal);
    }

    // MARK: 필터

    private UIElement BuildFilters()
    {
        var content = new StackPanel { Spacing = 10, Padding = new Thickness(16, 12, 16, 14) };
        content.Children.Add(EffectTiles(null, [SoundEffects.None]));
        foreach (var (title, effects) in SoundEffects.Groups) content.Children.Add(EffectTiles(title, effects));

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_amount, "필터 세기");
        _amount.Width = 200;
        _amount.ValueChanged += (_, e) =>
        {
            _amountText.Text = $"{Math.Round(e.NewValue)}%";
            if (_syncing) return;
            var amount = Math.Round(e.NewValue / 5) * 5 / 100;
            if (Math.Abs(AppSettings.SoundEffectAmount - amount) > 0.001) AppSettings.SoundEffectAmount = amount;
        };
        var amountControl = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _amount, _amountText } };

        var amountLabel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        amountLabel.Children.Add(Ui.Icon(Glyph.Filter, 13.5, Theme.TextSecondary));
        amountLabel.Children.Add(Label("세기"));
        return Section("필터", Card(content, Row(amountLabel, amountControl)), _effectNote);
    }

    private UIElement EffectTiles(string? title, IEnumerable<SoundEffect> effects)
    {
        var group = new StackPanel { Spacing = 6 };
        if (title != null) group.Children.Add(Ui.Text(title, 12, FontWeights.SemiBold, Theme.TextTertiary));
        var tiles = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 128, ItemHeight = 70 };
        foreach (var effect in effects)
        {
            var icon = Ui.Icon(Icons.Symbol(effect.Icon), 16.5, Theme.TextSecondary);
            var label = Ui.Text(effect.Title, 12, FontWeights.Medium, Theme.TextSecondary);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var tile = new Button
            {
                Content = new StackPanel { Spacing = 6, Children = { icon, label } },
                Width = 120,
                Height = 62,
                Padding = new Thickness(6),
                Background = Theme.Transparent,
                BorderBrush = Theme.Divider,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, effect.Title);
            ToolTipService.SetToolTip(tile, effect.Detail);
            tile.Click += (_, _) =>
            {
                if (AppSettings.SoundEffect != effect.Id) AppSettings.SoundEffect = effect.Id;
            };
            _effectTiles[effect.Id] = tile;
            tiles.Children.Add(tile);
        }
        group.Children.Add(tiles);
        return group;
    }

    // MARK: 소리 처리 상태

    private UIElement BuildAudioStatus()
    {
        _retryAudio.Click += (_, _) => _player.RetryAudio();
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(16, 12, 16, 12), ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
        _audioStatus.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(_audioStatus);
        _retryAudio.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_retryAudio, 1);
        row.Children.Add(_retryAudio);
        return Section("소리 처리 상태", Card(row),
            Footnote("소리는 Windows의 Edge WebView2 안에서 처리해요. 처리가 노래 소리를 받지 못하면 바로 원래 소리로 돌려요."));
    }

    private void RefreshAudioStatus()
    {
        var state = _player.IsAudioBlocked ? "blocked" : _player.AudioState;
        if (state == _shownAudioState) return;
        _shownAudioState = state;
        _audioStatus.Text = state switch
        {
            "running" => "켜짐 — 노래 소리에 이퀄라이저·필터를 걸고 있어요.",
            "neutral" => "바꿀 게 없어 원래 소리 그대로 지나가요.",
            "waiting" => "곡을 틀면 켜져요.",
            "suspended" => "잠시 멈춤 — 곡이 재생되면 다시 켜져요.",
            "blocked" or "silent" => "이 PC에서는 소리 처리가 노래 소리를 받지 못해서 원래 소리로 돌렸어요.",
            var other when other.StartsWith("error", StringComparison.Ordinal) => $"오류: {other[(other.IndexOf(':') + 1)..]}",
            _ => "꺼짐 — 원래 소리 그대로예요. 이퀄라이저를 켜고 평탄이 아닌 프리셋을 고르거나 필터를 고르면 켜져요.",
        };
        _retryAudio.Visibility = _player.IsAudioBlocked ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPlayerChangedForAudio()
    {
        if (_closed) return;
        if (!_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(OnPlayerChangedForAudio);
            return;
        }
        RefreshAudioStatus();
    }

    // MARK: 설정 값 → 컨트롤

    private void RefreshAudio()
    {
        if (_eqOn.IsOn != AppSettings.EqEnabled) _eqOn.IsOn = AppSettings.EqEnabled;
        RefreshPresetItems();
        var gains = Equalizer.CurrentGains;
        for (var i = 0; i < 11; i++)
        {
            var value = i == 0 ? AppSettings.EqPreamp : gains[i - 1];
            if (Math.Abs(_bandSliders[i].Value - value) > 0.01) _bandSliders[i].Value = value;
            _bandValues[i].Text = Db(value);
            _bandSliders[i].Opacity = AppSettings.EqEnabled ? 1 : 0.55;
        }

        var current = SoundEffects.Current;
        foreach (var (id, tile) in _effectTiles)
        {
            var selected = id == current.Id;
            tile.Background = selected ? Theme.Fill : Theme.Transparent;
            tile.BorderBrush = selected ? Theme.Accent : Theme.Divider;
            if (tile.Content is StackPanel { Children: [FrameworkElement icon, TextBlock label] })
            {
                Ui.SetIconBrush(icon, selected ? Theme.Accent : Theme.TextSecondary);
                label.Foreground = selected ? Theme.TextPrimary : Theme.TextSecondary;
            }
        }
        var amount = AppSettings.SoundEffectAmount * 100;
        if (Math.Abs(_amount.Value - amount) > 0.5) _amount.Value = amount;
        _amountText.Text = $"{Math.Round(amount)}%";
        _amount.IsEnabled = current.Id != "none";
        _effectNote.Text = current.Detail + (current.Id == "none" ? "" : " 세기를 줄이면 잔향·거칠기·회전이 약해져요.");
        RefreshAudioStatus();
    }
}
