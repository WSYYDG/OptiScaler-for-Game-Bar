using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Gaming.XboxGameBar;
using Windows.ApplicationModel;
using Windows.Data.Json;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace RalFsr.Widget
{
    public sealed partial class WidgetPage : Page
    {
        private XboxGameBarWidget _widget;
        private XboxGameBarAppTargetTracker _tracker;
        /// <summary>Refreshes while OptiScaler downloads, and while an installed game runs so the status badge stays live.</summary>
        private readonly DispatcherTimer _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        private string _exeDir;
        private bool _gameInstalled;
        private string _gameState = "";
        private string _antiCheatName = "";
        private string _installedMode = "standard";
        private bool _deviceSupported;
        private bool _deviceNvidia;
        private string _gameBarHint = "按 Win+G 打开 Game Bar";
        private bool _setupReady;
        private bool _suppressOverlayEvent;
        private readonly List<string> _scaleKeys = new List<string>();
        private bool _busy;
        private bool _notifyBusy;
        private readonly SemaphoreSlim _refreshGate = new SemaphoreSlim(1, 1);
        private int _stateSeq;
        private string _optiVersionsSig;
        private string _loaderChoicesSig;
        private string _installedSig;
        private int _installedCount;
        private bool _installedExpanded;
        private bool _suppressVersionEvent;
        private bool _suppressLoaderEvent;
        private string _loaderChoice = "";
        private string _loaderChoiceGame = "";
        private string _installMode = "standard";
        private string _modeSyncedGame = "";
        private string _modeSyncedMode = "";
        private bool _moreOpen;
        private bool _suppressPresetEvent;

        public WidgetPage()
        {
            InitializeComponent();
            _poll.Tick += async (s, e) =>
            {
                if (Window.Current.Visible) await RefreshAsync(quiet: true);
            };
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            try
            {
                await StartAsync(e);
            }
            catch (Exception ex)
            {
                CrashLog.Write("page start", ex);
                CrashLog.Show("page start", ex);
            }
        }

        private async Task StartAsync(NavigationEventArgs e)
        {
            _widget = e.Parameter as XboxGameBarWidget;
            if (_widget != null)
            {
                try
                {
                    // Lets Game Bar tell us the current game's name. Optional: the helper finds the game either way.
                    _tracker = new XboxGameBarAppTargetTracker(_widget);
                    _tracker.TargetChanged += OnTargetChanged;
                }
                catch (Exception)
                {
                    _tracker = null;
                }
            }

            PageScroll.BringIntoViewRequested += PageScroll_BringIntoViewRequested;

            // While the helper is being retried (right after an update, for example), say so instead of looking stuck.
            HostClient.Starting += OnHostStarting;

            Window.Current.VisibilityChanged += OnWindowVisibilityChanged;

            await TellHelperWidgetOpenedAsync();
            await RefreshAsync(quiet: false);

            FocusTop();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _poll.Stop();
            PageScroll.BringIntoViewRequested -= PageScroll_BringIntoViewRequested;
            HostClient.Starting -= OnHostStarting;
            Window.Current.VisibilityChanged -= OnWindowVisibilityChanged;
            if (_tracker != null) _tracker.TargetChanged -= OnTargetChanged;
            base.OnNavigatedFrom(e);
        }

        private async void OnTargetChanged(object sender, object args) =>
            await RunOnUi(() => RefreshAsync(quiet: true));

        private async void OnHostStarting(object sender, int attempt) =>
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                StatusText.Text = $"正在启动助手（第 {attempt}/3 次）…");

        private async void OnWindowVisibilityChanged(object sender, object args)
        {
            var visibility = args as Windows.UI.Core.VisibilityChangedEventArgs;
            if (visibility != null && !visibility.Visible) return;
            await TellHelperWidgetOpenedAsync();
            await RefreshAsync(quiet: true);
            FocusTop();
        }

        /// <summary>
        /// Every time the widget is shown: back to the top, with the controller selection on the main action. Without it,
        /// moving the controller into the widget from Game Bar entered from the bottom edge, so the selection landed on the
        /// 卸载 button at the end and the page opened scrolled to the bottom.
        /// </summary>
        private void FocusTop()
        {
            PageScroll.ChangeView(null, 0, null, disableAnimation: true);
            var first = PrimaryButton.Visibility == Visibility.Visible && GameActions.Visibility == Visibility.Visible
                ? (Control)PrimaryButton
                : RefreshButton;
            first.Focus(FocusState.Programmatic);
        }

        // ---------------------------------------------------------------- refresh and render

        private async Task RefreshAsync(bool quiet)
        {
            if (_busy) return;
            var seq = ++_stateSeq;
            await _refreshGate.WaitAsync();
            try
            {
                if (seq != _stateSeq || _busy) return; // a newer refresh or command superseded this response
                await RefreshCoreAsync(quiet, seq);
            }
            finally
            {
                _refreshGate.Release();
            }
        }

        private async Task RefreshCoreAsync(bool quiet, int seq)
        {
            if (!quiet) StatusText.Text = "";

            string targetName = "", targetIsGame = "false";
            try
            {
                if (_tracker != null && _tracker.Setting == XboxGameBarAppTargetSetting.Enabled)
                {
                    var target = _tracker.GetTarget();
                    if (target != null)
                    {
                        targetName = target.DisplayName ?? "";
                        targetIsGame = target.IsGame ? "true" : "false";
                    }
                }
            }
            catch (Exception)
            {
                // Target info is a hint only.
            }

            var state = await HostClient.SendAsync("state", "targetName", targetName, "targetIsGame", targetIsGame);
            if (seq != _stateSeq || _busy) return; // await gave a newer command/refresh time to supersede us
            if (!Json.Bool(state, "ok"))
            {
                RenderUnavailable(state);
                return;
            }

            Render(state);
        }

        /// <summary>The helper is gone or did not answer. Drop every old game/derived field so stale buttons from the
        /// last good state cannot send commands against a game that may no longer be current.</summary>
        private void RenderUnavailable(JsonObject state)
        {
            RenderGame(null);
            _deviceSupported = false;
            _setupReady = false;
            _gameInstalled = false;
            _exeDir = null;
            _gameState = "";
            _antiCheatName = "";
            _installedSig = null;
            _installedCount = 0;
            _moreOpen = false;
            ApplyMoreVisibility();
            GameName.Text = HostClient.JustUpdated() ? "请重启完成更新" : "助手未运行";
            GameMeta.Text = "";
            GameStatus.Text = Json.Str(state, "message");
            GameActions.Visibility = Visibility.Collapsed;
            InstalledPanel.Visibility = Visibility.Collapsed;
            _poll.Start();
        }

        private void Render(JsonObject state)
        {
            // Device
            var device = Json.Obj(state, "device");
            DeviceText.Text = Json.Str(device, "summary");
            _deviceSupported = Json.Bool(device, "supported");
            _deviceNvidia = Json.Bool(device, "nvidia");
            _gameBarHint = Json.Str(device, "gameBarHint", "按 Win+G 打开 Game Bar");
            // Shown for notes (official driver, experimental) as well as for unsupported devices.
            DeviceBanner.Visibility = Json.Bool(device, "showNote") ? Visibility.Visible : Visibility.Collapsed;
            DeviceBannerText.Text = Json.Str(device, "message");
            HideNoteButton.Visibility = Json.Bool(device, "canHideNote") ? Visibility.Visible : Visibility.Collapsed;

            // Follow the selected game's actual mode: a Lite install must reopen as Lite, not as Standard. Only sync
            // when the game or its recorded mode changes, so a deliberate pick for the next install still sticks.
            var game = Json.Obj(state, "game");
            SyncInstallMode(game);

            // Setup
            var opti = Json.Obj(state, "opti");
            var fsr4 = Json.Obj(state, "fsr4");
            var optiReady = Json.Bool(opti, "ready");
            var fsr4Ready = Json.Bool(fsr4, "ready");
            var optiBusy = Json.Bool(opti, "busy");
            _setupReady = optiReady && (_installMode == "standard" || (fsr4Ready && !_deviceNvidia));
            if (InstallModeCombo.Items.Count > 1)
            {
                foreach (var entry in InstallModeCombo.Items)
                {
                    if ((entry as ComboBoxItem)?.Tag as string == "lite")
                        (entry as ComboBoxItem).IsEnabled = !_deviceNvidia;
                }
            }

            _suppressVersionEvent = true;
            var versions = Json.Arr(opti, "versions");
            var selectedBuild = Json.Str(opti, "build");
            var versionParts = new List<string>();
            foreach (var item in versions)
            {
                if (item.ValueType != JsonValueType.Object) continue;
                var option = item.GetObject();
                versionParts.Add(Json.Str(option, "build") + "\u001f" + Json.Str(option, "label"));
            }
            var versionSig = string.Join("\u001e", versionParts);
            if (versionSig != _optiVersionsSig)
            {
                _optiVersionsSig = versionSig;
                OptiVersionCombo.Items.Clear();
                foreach (var item in versions)
                {
                    if (item.ValueType != JsonValueType.Object) continue;
                    var option = item.GetObject();
                    var build = Json.Str(option, "build");
                    OptiVersionCombo.Items.Add(new ComboBoxItem { Content = Json.Str(option, "label", build), Tag = build });
                }
            }
            var selectedIndex = -1;
            for (var i = 0; i < OptiVersionCombo.Items.Count; i++)
            {
                if ((OptiVersionCombo.Items[i] as ComboBoxItem)?.Tag as string == selectedBuild) { selectedIndex = i; break; }
            }
            OptiVersionCombo.SelectedIndex = selectedIndex;
            OptiVersionCombo.IsEnabled = versions.Count > 0;
            var versionsRoot = Json.Str(opti, "versionsRoot");
            VersionsFolderText.Text = versions.Count > 0
                ? "版本库：" + versionsRoot
                : "版本库为空。把完整 OptiScaler 包解压到：" + versionsRoot;
            _suppressVersionEvent = false;

            OptiText.Text = (optiReady && !optiBusy ? "就绪：" : "") + Json.Str(opti, "status", "正在获取 OptiScaler…");
            var fsr4Status = Json.Str(fsr4, "status");
            var fsr4Busy = Json.Bool(fsr4, "busy");
            if (_deviceNvidia)
                Fsr4Text.Text = "NVIDIA 显卡用标准模式即可，不需要 FSR 4.1.2 Lite 文件。";
            else if (fsr4Busy && !string.IsNullOrEmpty(fsr4Status))
                Fsr4Text.Text = fsr4Status; // download progress
            else if (fsr4Ready)
                Fsr4Text.Text = "就绪：OptiScaler 文件 " + Json.Str(fsr4, "version") +
                                (Json.Bool(fsr4, "verified") ? "，已验签的 AMD 驱动文件" : "");
            else
                Fsr4Text.Text = string.IsNullOrEmpty(fsr4Status)
                    ? "尚未载入 FSR 4.1.2 文件。请手动导入（离线）。"
                    : fsr4Status;

            // The manual import is a fallback: only offer it when the files aren't there and the download isn't running.
            ImportButton.Visibility = !_deviceNvidia && !fsr4Ready && !fsr4Busy
                ? Visibility.Visible
                : Visibility.Collapsed;

            _suppressOverlayEvent = true;
            OverlaySwitch.IsOn = Json.Bool(state, "overlay");
            _overlaySize = Json.Str(state, "overlaySize", "large");
            _overlayPosition = Json.Str(state, "overlayPosition", "topleft");
            RenderOverlayChoices();
            ShowOverlayOptions(OverlaySwitch.IsOn);
            NotifySwitch.IsOn = Json.Bool(state, "notify");
            AutoUpdateSwitch.IsOn = Json.Bool(state, "autoUpdate");
            var preset = Json.Obj(state, "preset");
            _suppressPresetEvent = true;
            SelectTag(PresetUpscalerCombo, Json.Str(preset, "upscaler", "auto"));
            SelectTag(PresetFsr4Combo, Json.Str(preset, "fsr4", "auto"));
            SelectTag(PresetFrameGenCombo, Json.Str(preset, "frameGen", "auto"));
            SelectTag(PresetOptiPatcherCombo, Json.Str(preset, "optiPatcher", "auto"));
            _suppressPresetEvent = false;
            RenderWidgetVersion(Json.Obj(state, "widget"));
            _suppressOverlayEvent = false;

            RenderGame(game);

            // Keep polling while downloading, or while an installed game isn't fully active yet / might change.
            var watchGame = game != null && Json.Bool(game, "installed");
            var widgetUpdating = Json.Bool(Json.Obj(state, "widget"), "updating"); // keep the progress bar moving
            // No !fsr4Ready here: with FSR 4 auto-download off, a missing file is a stable state, not progress.
            // Polling forever for it kept the widget refreshing every 2 s on every standard-mode-only install.
            if (Json.Bool(opti, "busy") || fsr4Busy || watchGame || widgetUpdating) _poll.Start(); else _poll.Stop();
            RenderInstalled(Json.Arr(state, "installed"));
            RenderUpdates(Json.Num(state, "updatesAvailable"));
            ApplyMoreVisibility();
        }

        private void SyncInstallMode(JsonObject game)
        {
            if (game == null)
            {
                _modeSyncedGame = "";
                _modeSyncedMode = "";
                return;
            }
            var exeDir = Json.Str(game, "exeDir");
            var installed = Json.Bool(game, "installed");
            var mode = installed ? Json.Str(game, "installMode", "standard") : "standard";
            if (string.Equals(_modeSyncedGame, exeDir, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_modeSyncedMode, mode, StringComparison.OrdinalIgnoreCase))
                return;
            _modeSyncedGame = exeDir;
            _modeSyncedMode = mode;
            if (!mode.Equals("lite", StringComparison.OrdinalIgnoreCase) || _deviceNvidia) mode = "standard";
            _installMode = mode;
            for (var i = 0; i < InstallModeCombo.Items.Count; i++)
            {
                if ((InstallModeCombo.Items[i] as ComboBoxItem)?.Tag as string == mode)
                {
                    InstallModeCombo.SelectedIndex = i;
                    break;
                }
            }
        }

        /// <summary>The LinkGame-style simple screen keeps setup and extra controls behind one toggle.</summary>
        private void ApplyMoreVisibility()
        {
            var more = _moreOpen ? Visibility.Visible : Visibility.Collapsed;
            MoreDetailsPanel.Visibility = more;
            SetupLabel.Visibility = more;
            SetupBorder.Visibility = more;
            NotifyNote.Visibility = more;
            UninstallButton.Visibility = more;
            PickGameButton.Visibility = more;
            InstalledPanel.Visibility = _moreOpen && _installedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void SelectTag(ComboBox combo, string value)
        {
            for (var i = 0; i < combo.Items.Count; i++)
            {
                if (combo.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Tag as string, value, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        }

        private void RenderGame(JsonObject game)
        {
            if (game == null)
            {
                _exeDir = null;
                _gameInstalled = false;
                _gameState = "";
                _antiCheatName = "";
                _loaderChoice = "";
                _loaderChoiceGame = "";
                _suppressLoaderEvent = true;
                LoaderCombo.Items.Clear();
                _loaderChoicesSig = null;
                LoaderCombo.SelectedIndex = -1;
                LoaderCombo.IsEnabled = false;
                _suppressLoaderEvent = false;
                GameName.Text = "未检测到游戏";
                GameMeta.Text = "";
                GameStatus.Text = "先启动游戏，然后 " + _gameBarHint + " 并打开这个小组件。";
                GameActions.Visibility = Visibility.Collapsed;
                ReinstallButton.Visibility = Visibility.Collapsed;
                ActiveBadge.Visibility = Visibility.Collapsed;
                ScalePanel.Visibility = Visibility.Collapsed;
                ResolutionPanel.Visibility = Visibility.Collapsed;
                ResolutionText.Visibility = Visibility.Collapsed;
                SwitchLoaderButton.Visibility = Visibility.Collapsed;
                CompatText.Visibility = Visibility.Collapsed;
                OptiPatcherStateText.Visibility = Visibility.Collapsed;
                RenderFrameGen(null);
                return;
            }

            RenderBadge(Json.Str(game, "activeStage"), Json.Str(game, "activeText"));

            SwitchLoaderButton.Visibility = Json.Bool(game, "canSwitchLoader") ? Visibility.Visible : Visibility.Collapsed;

            RenderResolution(game);

            _exeDir = Json.Str(game, "exeDir");
            _gameInstalled = Json.Bool(game, "installed");
            _gameState = Json.Str(game, "state");
            _antiCheatName = Json.Str(game, "antiCheat", "");
            _installedMode = Json.Str(game, "installMode", "standard");

            GameName.Text = Json.Str(game, "name");
            GameMeta.Text = Json.Str(game, "source") + "  |  " + Json.Str(game, "exeName");
            GameStatus.Text = Json.Str(game, "stateText");
            var overrideNote = Json.Str(game, "overrideNote"); // full-resolution note wins over the status text
            if (!string.IsNullOrEmpty(overrideNote)) GameStatus.Text = overrideNote;
            RenderCompat(Json.Obj(game, "compat"));
            RenderOptiPatcher(Json.Obj(game, "optiPatcher"));

            // Which OptiScaler build this game has, so it's clear whether "Update" did its job.
            var optiBuild = Json.Str(game, "optiBuild");
            if (_gameInstalledFromState(game) && !string.IsNullOrEmpty(optiBuild) && string.IsNullOrEmpty(overrideNote))
                GameStatus.Text += " · 版本：" + optiBuild + (Json.Bool(game, "optiOutdated") ? "，有新版可更新" : ".");
            GameActions.Visibility = Visibility.Visible;

            RenderLoaderChoices(game);
            SwitchLoaderSubText.Text = "当前：" + Json.Str(game, "loaderName", "自动") + " · 点它换一个";
            RenderScaleOptions(game);
            RenderFrameGen(Json.Obj(game, "frameGen"));

            // The game being played locks OptiScaler's files, so its uninstall waits until it closes.
            var waitForExit = _gameInstalled && Json.Bool(game, "running");
            _removeOnExit = Json.Bool(game, "removeOnExit");
            PrimaryButton.Visibility = waitForExit ? Visibility.Collapsed : Visibility.Visible;
            ExitUninstallButton.Visibility = waitForExit ? Visibility.Visible : Visibility.Collapsed;
            ReinstallButton.Visibility = _gameInstalled ? Visibility.Visible : Visibility.Collapsed;
            ReinstallButton.IsEnabled = false;
            if (_gameInstalled)
            {
                ReinstallText.Text = "更新";
                ReinstallButton.IsEnabled = _deviceSupported && _setupReady;
            }
            if (waitForExit)
            {
                ExitUninstallText.Text = _removeOnExit ? "取消卸载" : "卸载";
                ExitUninstallIcon.Glyph = _removeOnExit ? "\uE7A7" : "\uE74D";
                if (_removeOnExit) GameStatus.Text = "关闭游戏后会卸载 OptiScaler。";
            }
            else if (_gameInstalled)
            {
                PrimaryText.Text = "卸载";
                PrimaryIcon.Glyph = "\uE74D";
                PrimaryButton.IsEnabled = true;
                ReinstallText.Text = "更新";
                ReinstallButton.IsEnabled = _deviceSupported && _setupReady;
            }
            else
            {
                var manual = _gameState == "ManualOptiScaler";
                var antiCheatState = _gameState == "AntiCheat";
                var manualAnti = manual && !string.IsNullOrEmpty(_antiCheatName);
                PrimaryText.Text = manual
                    ? (manualAnti ? "我已了解风险，仍要接管" : "接管已有 OptiScaler")
                    : antiCheatState
                        ? "我已了解风险，仍要安装"
                        : (_installMode == "standard" ? "安装 OptiScaler" : "安装 FSR 4.1.2 Lite");
                PrimaryIcon.Glyph = manual ? (manualAnti ? "\uE7BA" : "\uE7FA") : antiCheatState ? "\uE7BA" : "\uE896";
                PrimaryButton.IsEnabled = (manual || antiCheatState || Json.Bool(game, "canInstall")) &&
                                          _deviceSupported && _setupReady;
                if ((manual || antiCheatState || Json.Bool(game, "canInstall")) && !_setupReady)
                    GameStatus.Text += _installMode == "standard"
                        ? " 请先在下面选择 OptiScaler 版本。"
                        : " 请先在下面完成设置再安装。";
            }

            // Installed status is already shown by the active badge + game line; keep errors and override notes.
            GameStatus.Visibility = _gameInstalled && string.IsNullOrEmpty(overrideNote) && !_removeOnExit
                ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>Fills the loader (injection) dropdown. Names already owned by the game are shown but disabled.</summary>
        private void RenderLoaderChoices(JsonObject game)
        {
            var choices = Json.Arr(game, "loaderChoices");
            var current = Json.Str(game, "loaderName");
            if (!_gameInstalled && !string.IsNullOrEmpty(_loaderChoice) && _loaderChoiceGame == _exeDir)
                current = _loaderChoice;

            _suppressLoaderEvent = true;
            var sigParts = new List<string>();
            foreach (var item in choices)
            {
                if (item.ValueType != JsonValueType.Object) continue;
                var option = item.GetObject();
                sigParts.Add(Json.Str(option, "name") + "\u001f" + Json.Bool(option, "available"));
            }
            var sig = string.Join("\u001e", sigParts);
            if (sig != _loaderChoicesSig)
            {
                _loaderChoicesSig = sig;
                LoaderCombo.Items.Clear();
                foreach (var item in choices)
                {
                    if (item.ValueType != JsonValueType.Object) continue;
                    var option = item.GetObject();
                    var name = Json.Str(option, "name");
                    var available = Json.Bool(option, "available");
                    LoaderCombo.Items.Add(new ComboBoxItem
                    {
                        Content = available ? name : name + "（已被占用）",
                        Tag = name,
                        IsEnabled = available,
                    });
                }
            }
            var selectedIndex = -1;
            for (var i = 0; i < LoaderCombo.Items.Count; i++)
            {
                var item = LoaderCombo.Items[i] as ComboBoxItem;
                if (item?.IsEnabled == true && (item.Tag as string)?.Equals(current, StringComparison.OrdinalIgnoreCase) == true)
                {
                    selectedIndex = i;
                    break;
                }
            }
            if (selectedIndex < 0)
            {
                for (var i = 0; i < LoaderCombo.Items.Count; i++)
                {
                    if ((LoaderCombo.Items[i] as ComboBoxItem)?.IsEnabled == true)
                    {
                        selectedIndex = i;
                        break;
                    }
                }
            }
            LoaderCombo.SelectedIndex = selectedIndex;
            LoaderCombo.IsEnabled = _gameInstalled ? Json.Bool(game, "canSwitchLoader") : choices.Count > 0;
            _suppressLoaderEvent = false;
        }

        /// <summary>Short chip labels for the render resolution keys; the helper's longer labels are the fallback.</summary>
        private static string ChipLabel(string key, string label)
        {
            switch (key)
            {
                case "game": return "游戏决定";
                case "native": return "原生";
                case "quality": return "质量";
                case "balanced": return "均衡";
                case "performance": return "性能";
                default: return label;
            }
        }

        /// <summary>
        /// Fills the render resolution chips for an installed game and marks its current choice in red. The chips are
        /// built once; later refreshes only move the highlight, so controller focus stays on the chip just pressed.
        /// </summary>
        private string _scaleShownFor = "";

        private void RenderScaleOptions(JsonObject game)
        {
            // The game's own graphics settings pick the render resolution. The override is only shown for 个游戏 that
            // already have one, so it can be changed or undone; it stays up for that game once shown, so focus isn't
            // lost when "游戏默认" is picked.
            var exeDir = Json.Str(game, "exeDir");
            var overridden = Json.Str(game, "renderScale", "game") != "game";
            if (!Json.Bool(game, "installed") || (!overridden && _scaleShownFor != exeDir))
            {
                ScalePanel.Visibility = Visibility.Collapsed;
                return;
            }
            _scaleShownFor = exeDir;

            var options = Json.Arr(game, "renderScales");
            if (ScaleChips.Children.Count != options.Count)
            {
                ScaleChips.Children.Clear();
                ScaleChips.ColumnDefinitions.Clear();
                _scaleKeys.Clear();
                foreach (var item in options)
                {
                    if (item.ValueType != JsonValueType.Object) continue;
                    var o = item.GetObject();
                    var key = Json.Str(o, "key");
                    var chip = new Button
                    {
                        Style = (Style)Resources["ChipButton"],
                        Content = ChipLabel(key, Json.Str(o, "label")),
                        Tag = key,
                    };
                    ToolTipService.SetToolTip(chip, Json.Str(o, "label"));
                    chip.Click += ScaleChip_Click;
                    ScaleChips.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    Grid.SetColumn(chip, _scaleKeys.Count);
                    ScaleChips.Children.Add(chip);
                    _scaleKeys.Add(key);
                }
            }

            var current = Json.Str(game, "renderScale", "game");
            foreach (var child in ScaleChips.Children)
            {
                var chip = child as Button;
                if (chip == null) continue;
                var on = (chip.Tag as string) == current;
                chip.Background = on ? (Brush)Application.Current.Resources["RalRedBrush"] : (Brush)Application.Current.Resources["ChipBrush"];
                chip.Foreground = new SolidColorBrush(on ? Colors.White : Color.FromArgb(255, 0xB9, 0xBF, 0xCA));
                chip.FontWeight = on ? Windows.UI.Text.FontWeights.SemiBold : Windows.UI.Text.FontWeights.Normal;
            }
            ScalePanel.Visibility = Visibility.Visible;
        }

        private async void ScaleChip_Click(object sender, RoutedEventArgs e)
        {
            var key = (sender as Button)?.Tag as string;
            if (string.IsNullOrEmpty(_exeDir) || string.IsNullOrEmpty(key)) return;
            await RunCommandAsync("renderScale", "exeDir", _exeDir, "value", key);
        }

        /// <summary>"1280 x 720" to "1920 x 1080" with a bar for the render share of the output width.</summary>
        private void RenderResolution(JsonObject game)
        {
            var rw = (int)Json.Num(game, "renderWidth");
            var rh = (int)Json.Num(game, "renderHeight");
            var dw = (int)Json.Num(game, "displayWidth");
            var dh = (int)Json.Num(game, "displayHeight");
            if (rw > 0 && dw > 0)
            {
                RenderResText.Text = rh > 0 ? rw + " \u00D7 " + rh : rw + " 宽";
                OutputResText.Text = dh > 0 ? dw + " \u00D7 " + dh : dw + " 宽";
                ResolutionBar.Value = Math.Min(100, Math.Round(100.0 * rw / dw));
                ResolutionPanel.Visibility = Visibility.Visible;
                ResolutionText.Visibility = Visibility.Collapsed;
                return;
            }
            ResolutionPanel.Visibility = Visibility.Collapsed;
            var text = Json.Str(game, "resolutionText");
            ResolutionText.Text = text;
            ResolutionText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---------------------------------------------------------------- Experimental: frame generation

        private bool _suppressFgEvent;
        private bool _experimentalExpanded;
        private string _experimentalGame;

        /// <summary>
        /// The Experimental section: frame generation for DirectX 12 个游戏 with 已安装 OptiScaler (the helper sends
        /// nothing otherwise). Starts closed for each game, or open when frame generation is already on in it.
        /// </summary>
        private void RenderFrameGen(JsonObject fg)
        {
            FgBadge.Visibility = Visibility.Collapsed;
            if (fg == null)
            {
                ExperimentalPanel.Visibility = Visibility.Collapsed;
                _experimentalGame = null;
                return;
            }

            var enabled = Json.Bool(fg, "enabled");
            if (_experimentalGame != _exeDir)
            {
                _experimentalGame = _exeDir;
                _experimentalExpanded = enabled;
            }
            UpdateExperimentalToggle();
            ExperimentalPanel.Visibility = Visibility.Visible;

            var badge = Json.Str(fg, "activeText");
            FgBadgeText.Text = badge;
            FgBadge.Visibility = string.IsNullOrEmpty(badge) ? Visibility.Collapsed : Visibility.Visible;

            // Games with their own FSR frame generation: just say where to turn it on.
            var own = Json.Bool(fg, "ownFsrFg");
            OwnFsrFgText.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
            FgControls.Visibility = own ? Visibility.Collapsed : Visibility.Visible;
            if (own) return;

            var input = Json.Str(fg, "input");
            var output = Json.Str(fg, "output", "fsrfg");
            _suppressFgEvent = true;
            try
            {
                FgSwitch.IsOn = enabled;
                FgHudFixSwitch.IsOn = Json.Bool(fg, "hudFix");
                FgImmediateSwitch.IsOn = Json.Bool(fg, "immediate");
            }
            finally
            {
                _suppressFgEvent = false;
            }

            switch (input)
            {
                case "dlssg":
                    FgInputText.Text = "使用游戏自己的 DLSS 帧生成；也请在游戏设置里开启 DLSS 帧生成。";
                    break;
                case "nukems":
                    FgInputText.Text = "通过 Nukem 的 FSR 3 帧生成来使用游戏的 DLSS 帧生成。" +
                                       "也请在游戏设置里开启 DLSS 帧生成。";
                    break;
                default:
                    FgInputText.Text = "此游戏没有自己的帧生成，由 OptiScaler 添加（OptiFG）。";
                    break;
            }

            var restart = Json.Str(fg, "restartText");
            FgRestartText.Text = restart;
            FgRestartBanner.Visibility = string.IsNullOrEmpty(restart) ? Visibility.Collapsed : Visibility.Visible;

            var presetNote = Json.Str(fg, "presetNote");
            FgPresetText.Text = presetNote;
            FgPresetText.Visibility = string.IsNullOrEmpty(presetNote) ? Visibility.Collapsed : Visibility.Visible;
            var hudFixWarning = Json.Str(fg, "hudFixWarning");
            FgHudFixWarning.Text = hudFixWarning;
            FgHudFixWarning.Visibility = string.IsNullOrEmpty(hudFixWarning) ? Visibility.Collapsed : Visibility.Visible;

            FgOptions.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            // Nukem's always outputs FSR 3 frame generation; fine-tuning only applies to OptiFG.
            FgOutputChips.Visibility = input == "nukems" ? Visibility.Collapsed : Visibility.Visible;
            FgXessText.Visibility = input != "nukems" && output == "xefg" ? Visibility.Visible : Visibility.Collapsed;
            FgFineTune.Visibility = input == "optifg" ? Visibility.Visible : Visibility.Collapsed;
            FgLimitText.Text = ((int)Json.Num(fg, "hudLimit")).ToString();
            HighlightChip(FgFsrChip, output != "xefg");
            HighlightChip(FgXessChip, output == "xefg");
        }

        private static void HighlightChip(Button chip, bool on)
        {
            chip.Background = on ? (Brush)Application.Current.Resources["RalRedBrush"] : (Brush)Application.Current.Resources["ChipBrush"];
            chip.Foreground = new SolidColorBrush(on ? Colors.White : Color.FromArgb(255, 0xB9, 0xBF, 0xCA));
            chip.FontWeight = on ? Windows.UI.Text.FontWeights.SemiBold : Windows.UI.Text.FontWeights.Normal;
        }

        private void UpdateExperimentalToggle()
        {
            ExperimentalChevron.Text = _experimentalExpanded ? "▾" : "▸";
            ExperimentalBody.Visibility = _experimentalExpanded ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void HideNote_Click(object sender, RoutedEventArgs e)
        {
            await RunCommandAsync("hideDeviceNote");
            FocusTop(); // the notice and its button are gone: keep the controller selection at the top
        }

        private void ExperimentalToggle_Click(object sender, RoutedEventArgs e)
        {
            _experimentalExpanded = !_experimentalExpanded;
            UpdateExperimentalToggle();
        }

        private async Task SetFrameGenAsync(string what, string value)
        {
            if (string.IsNullOrEmpty(_exeDir)) return;
            await RunCommandAsync("frameGen", "exeDir", _exeDir, "what", what, "value", value);
        }

        private async void FgSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_suppressFgEvent) return;
            await SetFrameGenAsync("enabled", FgSwitch.IsOn ? "true" : "false");
        }

        private async void FgOutput_Click(object sender, RoutedEventArgs e)
        {
            var value = (sender as Button)?.Tag as string;
            if (!string.IsNullOrEmpty(value)) await SetFrameGenAsync("output", value);
        }

        private async void FgHudFix_Toggled(object sender, RoutedEventArgs e)
        {
            if (_suppressFgEvent) return;
            await SetFrameGenAsync("hudFix", FgHudFixSwitch.IsOn ? "true" : "false");
        }

        private async void FgLimit_Click(object sender, RoutedEventArgs e)
        {
            var step = (sender as Button)?.Tag as string;
            if (!string.IsNullOrEmpty(step)) await SetFrameGenAsync("hudLimit", step);
        }

        private async void FgImmediate_Toggled(object sender, RoutedEventArgs e)
        {
            if (_suppressFgEvent) return;
            await SetFrameGenAsync("immediate", FgImmediateSwitch.IsOn ? "true" : "false");
        }

        private async void FgReset_Click(object sender, RoutedEventArgs e) => await SetFrameGenAsync("reset", "");

        private async void SwitchLoader_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_exeDir)) await RunCommandAsync("switchLoader", "exeDir", _exeDir);
        }

        private void RenderBadge(string stage, string text)
        {
            if (string.IsNullOrEmpty(text) || stage == "None")
            {
                ActiveBadge.Visibility = Visibility.Collapsed;
                return;
            }

            // Green when OptiScaler is running, amber for "almost there" and "running, but not Lite".
            var color = stage == "Active"
                ? Color.FromArgb(255, 0x39, 0xC2, 0x7A)
                : Color.FromArgb(255, 0xE8, 0xA2, 0x3A);

            ActiveDot.Fill = new SolidColorBrush(color);
            ActiveBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x99, color.R, color.G, color.B));
            ActiveBadge.Background = new SolidColorBrush(Color.FromArgb(0x26, color.R, color.G, color.B));
            ActiveText.Text = text;
            ActiveText.Foreground = new SolidColorBrush(stage == "Active" ? Color.FromArgb(255, 0x9E, 0xE6, 0xBD) : Color.FromArgb(255, 0xF2, 0xC2, 0x7A));
            ActiveIcon.Glyph = stage == "Active" ? "\uE930" : "\uE7BA";
            ActiveIcon.Foreground = new SolidColorBrush(color);
            ActiveBadge.Visibility = Visibility.Visible;
        }

        private static bool _gameInstalledFromState(JsonObject game) => Json.Bool(game, "installed");

        private void RenderCompat(JsonObject compat)
        {
            var text = Json.Str(compat, "text");
            var warn = Json.Str(compat, "status") == "NotWorking" || Json.Str(compat, "status") == "Mixed";
            CompatText.Text = text;
            CompatText.Foreground = (Brush)Application.Current.Resources[warn ? "WarnBrush" : "MutedBrush"];
            CompatText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void RenderOptiPatcher(JsonObject op)
        {
            if (op == null)
            {
                OptiPatcherStateText.Visibility = Visibility.Collapsed;
                return;
            }
            var listLoaded = Json.Bool(op, "listLoaded");
            var listed = Json.Bool(op, "listed");
            var supported = Json.Bool(op, "supported");
            var needed = Json.Bool(op, "needed");
            var installed = Json.Str(op, "installed");
            var present = Json.Bool(op, "present");
            var preset = Json.Str(op, "preset", "auto");

            string text;
            if (!Json.Bool(op, "applicable")) text = "OptiPatcher：NVIDIA 显卡自带 DLSS，不需要安装。";
            else if (!listLoaded) text = "OptiPatcher：兼容名单还没加载完，稍后刷新。";
            else if (supported) text = "OptiPatcher：兼容名单已确认支持。";
            else if (listed) text = "OptiPatcher：兼容名单有这款，但没有标记 OptiPatcher。";
            else text = "OptiPatcher：兼容名单里没找到这款。";

            if (!string.IsNullOrEmpty(installed)) text += $" 已安装（{installed}）。";
            else if (present) text += " 已检测到 OptiPatcher.asi（手动安装）。";
            else if (needed && preset != "off") text += " 安装 / 接管时会自动装上。";
            if (preset == "on" && string.IsNullOrEmpty(installed)) text += " 当前预设：安装。";
            if (preset == "off") text += " 当前预设：不安装。";

            OptiPatcherStateText.Text = text;
            OptiPatcherStateText.Foreground = (Brush)Application.Current.Resources[
                supported || !string.IsNullOrEmpty(installed) ? "GoodTextBrush" : "MutedBrush"];
            OptiPatcherStateText.Visibility = Visibility.Visible;
        }

        private void RenderUpdates(double count)
        {
            var n = (int)count;
            UpdateAllButton.Content = n == 1 ? "更新 1 个游戏到新版 OptiScaler" : "更新 " + n + " 个游戏到新版 OptiScaler";
            UpdateAllButton.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void UpdateAll_Click(object sender, RoutedEventArgs e)
        {
            UpdateAllButton.IsEnabled = false;
            try { await RunCommandAsync("updateAll"); }
            finally { UpdateAllButton.IsEnabled = true; }
        }

        private void InstalledToggle_Click(object sender, RoutedEventArgs e)
        {
            _installedExpanded = !_installedExpanded;
            UpdateInstalledToggle();
        }

        private void UpdateInstalledToggle()
        {
            var games = _installedCount == 1 ? "1 个游戏" : _installedCount + " 个游戏";
            InstalledToggleText.Text = "已安装的游戏：" + games + (_installedExpanded ? "  \u25BE" : "  \u25B8");
            InstalledListPanel.Visibility = _installedExpanded ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>"OptiScaler v10.0.0-pre1 (Oct 25, 2026) · update available", or that it's running.</summary>
        private static string InstalledNote(JsonObject o)
        {
            var build = Json.Str(o, "build");
            var note = string.IsNullOrEmpty(build) ? "已安装 OptiScaler" : build;
            return note;
        }

        private void RenderInstalled(JsonArray installed)
        {
            var sigParts = new List<string>();
            foreach (var item in installed)
            {
                if (item.ValueType != JsonValueType.Object) continue;
                var o = item.GetObject();
                sigParts.Add(Json.Str(o, "name") + "\u001f" + Json.Str(o, "exeDir") + "\u001f" +
                             Json.Str(o, "build") + "\u001f" + Json.Bool(o, "running") + "\u001f" +
                             Json.Bool(o, "outdated") + "\u001f" + InstalledNote(o));
            }
            var installedSig = string.Join("\u001e", sigParts);
            if (installedSig == _installedSig) return;
            _installedSig = installedSig;

            var rows = new List<InstalledRow>();
            foreach (var item in installed)
            {
                if (item.ValueType != JsonValueType.Object) continue;
                var o = item.GetObject();
                var row = new InstalledRow
                {
                    Name = Json.Str(o, "name"),
                    ExeDir = Json.Str(o, "exeDir"),
                    Note = InstalledNote(o),
                };
                // Tags: running now (green) wins over a pending update (amber).
                if (Json.Bool(o, "running"))
                {
                    row.Status = "运行中";
                    row.StatusForeground = (Brush)Application.Current.Resources["GoodTextBrush"];
                    row.StatusBackground = (Brush)Application.Current.Resources["GoodTintBrush"];
                }
                else if (Json.Bool(o, "outdated"))
                {
                    row.Status = "可更新";
                    row.StatusForeground = (Brush)Application.Current.Resources["WarnTextBrush"];
                    row.StatusBackground = (Brush)Application.Current.Resources["WarnTintBrush"];
                }
                rows.Add(row);
            }
            InstalledList.ItemsSource = rows;
            _installedCount = rows.Count;
            UpdateInstalledToggle();
            InstalledPanel.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---------------------------------------------------------------- actions

        private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync(quiet: false);

        private async void OptiVersionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressVersionEvent) return;
            var build = (OptiVersionCombo.SelectedItem as ComboBoxItem)?.Tag as string;
            if (!string.IsNullOrEmpty(build)) await RunCommandAsync("selectOpti", "build", build);
        }

        private async void LoaderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressLoaderEvent) return;
            var loader = (LoaderCombo.SelectedItem as ComboBoxItem)?.Tag as string;
            if (string.IsNullOrEmpty(_exeDir) || string.IsNullOrEmpty(loader)) return;
            if (_gameInstalled)
            {
                await RunCommandAsync("setLoader", "exeDir", _exeDir, "loader", loader);
            }
            else
            {
                _loaderChoice = loader;
                _loaderChoiceGame = _exeDir;
                StatusText.Text = "安装时将使用 " + loader;
            }
        }

        private async void InstallModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var mode = (InstallModeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "standard";
            if (mode == _installMode) return;
            _installMode = mode;
            await RefreshAsync(quiet: true);
        }

        private async void PickGameButton_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
            picker.FileTypeFilter.Add(".exe");
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;
            if (string.IsNullOrEmpty(file.Path))
            {
                StatusText.Text = "无法读取所选 exe 的路径。";
                return;
            }
            await RunCommandAsync("addManualGame", "path", file.Path);
        }

        private async void AddOptiVersion_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new ContentDialog
            {
                Title = "添加 OptiScaler 版本",
                Content = "选择你下载的 OptiScaler 包：zip / 7z 压缩包，或已经解压的文件夹。\n" +
                          "包里要有 OptiScaler.dll。会复制进版本库并设为默认，不会联网下载。",
                PrimaryButtonText = "选压缩包",
                SecondaryButtonText = "选文件夹",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
            };
            var choice = await dialog.ShowAsync();
            if (choice == ContentDialogResult.None) return;

            string path = null;
            if (choice == ContentDialogResult.Primary)
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads };
                picker.FileTypeFilter.Add(".zip");
                picker.FileTypeFilter.Add(".7z");
                path = (await picker.PickSingleFileAsync())?.Path;
            }
            else
            {
                var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
                picker.FileTypeFilter.Add("*");
                path = (await picker.PickSingleFolderAsync())?.Path;
            }
            if (string.IsNullOrEmpty(path)) return;
            await RunCommandAsync("importOpti", "path", path);
        }

        private async Task<bool> ConfirmAntiCheatAsync()
        {
            if (string.IsNullOrEmpty(_antiCheatName)) return true;
            var dialog = new ContentDialog
            {
                Title = "检测到反作弊，仍要继续？",
                Content = $"在游戏目录里检测到 {_antiCheatName}。\n\n" +
                          "注入 OptiScaler 可能被反作弊拦截，甚至导致账号被封。\n" +
                          "确定要承担风险继续吗？",
                PrimaryButtonText = "我已了解风险，继续",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
            };
            UseRedPrimaryButton(dialog, makeDefault: false);
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }

        private async void Primary_Click(object sender, RoutedEventArgs e)
        {
            var exeDir = _exeDir;
            if (string.IsNullOrEmpty(exeDir)) return;
            if (_gameInstalled)
            {
                await RunCommandAsync("remove", "exeDir", exeDir);
                return;
            }
            if (_gameState == "ManualOptiScaler")
            {
                var mode = _installMode;
                var antiCheat = _antiCheatName;
                var target = mode == "standard" ? "普通 OptiScaler" : "FSR 4.1.2 Lite";
                var risky = !string.IsNullOrEmpty(antiCheat);
                var backupBox = new CheckBox
                {
                    Content = "接管前备份现在的手动版（推荐，卸载时可还原）",
                    IsChecked = true,
                    Margin = new Thickness(0, 8, 0, 0),
                };
                var adoptContent = new StackPanel();
                if (risky)
                {
                    adoptContent.Children.Add(new TextBlock
                    {
                        Text = $"在游戏目录里检测到 {antiCheat}（反作弊）。\n\n" +
                               "注入 OptiScaler 可能被反作弊拦截，甚至导致账号被封。\n" +
                               "确定要承担风险继续吗？",
                        TextWrapping = TextWrapping.Wrap,
                    });
                }
                adoptContent.Children.Add(new TextBlock
                {
                    Text = $"会用当前选中的版本以「{target}」方式安装，并改由小组件管理。",
                    TextWrapping = TextWrapping.Wrap,
                });
                adoptContent.Children.Add(backupBox);
                adoptContent.Children.Add(new TextBlock
                {
                    Text = "不勾选：不保留原来的手动版，卸载后不会恢复。",
                    FontSize = 12,
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap,
                });
                var dialog = new ContentDialog
                {
                    Title = risky ? "检测到反作弊，仍要接管？" : "接管已有 OptiScaler？",
                    Content = adoptContent,
                    PrimaryButtonText = risky ? "我已了解风险，继续接管" : "接管",
                    CloseButtonText = "取消",
                    DefaultButton = risky ? ContentDialogButton.Close : ContentDialogButton.Primary,
                };
                UseRedPrimaryButton(dialog, makeDefault: !risky);
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                if (!string.Equals(exeDir, _exeDir, StringComparison.OrdinalIgnoreCase))
                {
                    StatusText.Text = "游戏已切换，请重新确认。";
                    return;
                }
                var backupOld = backupBox.IsChecked == true;
                await RunCommandAsync("adoptManual", "exeDir", exeDir, "mode", mode,
                    "allowAntiCheat", risky ? "true" : "false", "backupOld", backupOld ? "true" : "false");
                return;
            }
            if (_gameState == "AntiCheat" && !await ConfirmAntiCheatAsync()) return;
            if (!string.Equals(exeDir, _exeDir, StringComparison.OrdinalIgnoreCase))
            {
                StatusText.Text = "游戏已切换，请重新确认。";
                return;
            }
            var loader = (LoaderCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
            await RunCommandAsync("install", "exeDir", exeDir, "loader", loader, "mode", _installMode,
                "allowAntiCheat", string.IsNullOrEmpty(_antiCheatName) ? "false" : "true");
        }

        private async void ReinstallButton_Click(object sender, RoutedEventArgs e)
        {
            var exeDir = _exeDir;
            var mode = _installMode;
            if (string.IsNullOrEmpty(exeDir) || !_gameInstalled) return;
            var target = mode == "standard" ? "普通 OptiScaler" : "FSR 4.1.2 Lite";
            var switching = !string.Equals(mode, _installedMode, StringComparison.OrdinalIgnoreCase);
            var dialog = new ContentDialog
            {
                Title = switching ? "切换安装模式并重装？" : "更新 OptiScaler？",
                Content = switching
                    ? "你选了不同的安装模式「" + target + "」。切换模式需要先卸载再重装，OptiScaler.ini 的设置会重置。" +
                      "如果游戏正在运行，会等它关闭后自动重装。"
                    : "会用当前选中的版本更新这个游戏。OptiScaler.ini 会逐项合并：你改过的设置保留，新版本的默认值和新增项会补上。" +
                      "如果已是最新，只会提示已是最新；如果游戏正在运行，会等它关闭后自动更新。",
                PrimaryButtonText = switching ? "切换并重装" : "更新",
                CloseButtonText = "取消",
            };
            if (switching) UseRedPrimaryButton(dialog);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            if (!string.Equals(exeDir, _exeDir, StringComparison.OrdinalIgnoreCase))
            {
                StatusText.Text = "游戏已切换，请重新确认。";
                return;
            }
            await RunCommandAsync("updateGame", "exeDir", exeDir, "mode", mode);
        }

        private void MoreToggle_Click(object sender, RoutedEventArgs e)
        {
            _moreOpen = !_moreOpen;
            MoreToggleText.Text = _moreOpen ? "收起设置" : "更多设置";
            MoreChevron.Text = _moreOpen ? "\u25BE" : "\u25B8";
            ApplyMoreVisibility();
        }

        private async void PresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressPresetEvent) return;
            var value = ((sender as ComboBox)?.SelectedItem as ComboBoxItem)?.Tag as string;
            if (string.IsNullOrEmpty(value)) return;
            var what = ReferenceEquals(sender, PresetUpscalerCombo) ? "upscaler"
                : ReferenceEquals(sender, PresetFsr4Combo) ? "fsr4"
                : ReferenceEquals(sender, PresetFrameGenCombo) ? "framegen"
                : "optipatcher";
            await RunCommandAsync("preset", "what", what, "value", value);
        }

        private bool _removeOnExit;

        /// <summary>"卸载 when the game closes" (asks first), or cancels it.</summary>
        private async void ExitUninstall_Click(object sender, RoutedEventArgs e)
        {
            var exeDir = _exeDir;
            var removeOnExit = _removeOnExit;
            if (string.IsNullOrEmpty(exeDir)) return;
            if (!removeOnExit)
            {
                var dialog = new ContentDialog
                {
                    Title = "关闭游戏后卸载？",
                    Content = "游戏运行时 Windows 会锁住 OptiScaler 的文件。关掉游戏后，" +
                              "OptiScaler 会被卸载，游戏文件夹会恢复原样。",
                    PrimaryButtonText = "卸载",
                    CloseButtonText = "取消",
                };
                UseRedPrimaryButton(dialog);
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            }
            if (!string.Equals(exeDir, _exeDir, StringComparison.OrdinalIgnoreCase))
            {
                StatusText.Text = "游戏已切换，请重新确认。";
                return;
            }
            await RunCommandAsync("removeOnExit", "exeDir", exeDir, "on", removeOnExit ? "false" : "true");
        }

        /// <summary>A row in the Installed list: asks first, since the whole row is the button.</summary>
        private async void Remove_Click(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            var dir = button?.Tag as string;
            if (string.IsNullOrEmpty(dir)) return;
            var row = button.DataContext as InstalledRow;
            var dialog = new ContentDialog
            {
                Title = "卸载 " + (row != null ? row.Name : "这个游戏") + " 的 OptiScaler？",
                Content = "这会从游戏里移除 OptiScaler，并把游戏文件夹恢复原样。",
                PrimaryButtonText = "卸载",
                CloseButtonText = "取消",
                            };
            UseRedPrimaryButton(dialog);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            await RunCommandAsync("remove", "exeDir", dir);
        }

        private string _overlaySize = "large";
        private string _overlayPosition = "topleft";

        /// <summary>Marks the chosen size and corner in red.</summary>
        private void RenderOverlayChoices()
        {
            foreach (var grid in new[] { OverlaySizeChips, OverlayPositionChips })
            {
                foreach (var child in grid.Children)
                {
                    var chip = child as Button;
                    if (chip == null) continue;
                    var key = chip.Tag as string;
                    var on = key == _overlaySize || key == _overlayPosition;
                    chip.Background = on ? (Brush)Application.Current.Resources["RalRedBrush"] : (Brush)Application.Current.Resources["ChipBrush"];
                    chip.Foreground = new SolidColorBrush(on ? Colors.White : Color.FromArgb(255, 0xB9, 0xBF, 0xCA));
                    chip.FontWeight = on ? Windows.UI.Text.FontWeights.SemiBold : Windows.UI.Text.FontWeights.Normal;
                }
            }
        }

        /// <summary>
        /// Shows or hides the size and corner buttons, with the D-pad routes into and out of them. The page's
        /// distance-based D-pad navigation skipped these small buttons (as it did the Installed rows), so every route is
        /// set by hand: the overlay switch leads down into Size, Size into Position, Position out to the support report.
        /// </summary>
        private void ShowOverlayOptions(bool on)
        {
            OverlayOptions.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            var sizes = ChipRows(OverlaySizeChips);
            var corners = ChipRows(OverlayPositionChips);
            if (sizes.Count == 0 || corners.Count == 0) return;

            OverlaySwitch.XYFocusDown = on ? sizes[0][0] : null;
            SupportReportButton.XYFocusUp = on ? corners[corners.Count - 1][0] : null;
            if (!on) return;

            LinkChips(sizes, OverlaySwitch, corners[0]);
            LinkChips(corners, sizes[sizes.Count - 1], SupportReportButton);
        }

        /// <summary>The chip buttons of a grid, row by row, each row left to right.</summary>
        private static List<List<Button>> ChipRows(Grid grid)
        {
            var rows = new List<List<Button>>();
            for (var r = 0; r < Math.Max(1, grid.RowDefinitions.Count); r++)
            {
                var row = new List<Button>();
                for (var c = 0; c < Math.Max(1, grid.ColumnDefinitions.Count); c++)
                    foreach (var child in grid.Children)
                        if (child is Button b && Grid.GetRow(b) == r && Grid.GetColumn(b) == c) row.Add(b);
                if (row.Count > 0) rows.Add(row);
            }
            return rows;
        }

        /// <summary>
        /// Left and right within a row, up and down between rows (to the nearest column), the first row up to
        /// <paramref name="above"/> and the last row down to <paramref name="below"/> (a single element, or the
        /// nearest button of another chip row).
        /// </summary>
        private static void LinkChips(List<List<Button>> rows, object above, object below)
        {
            for (var r = 0; r < rows.Count; r++)
            {
                var row = rows[r];
                for (var c = 0; c < row.Count; c++)
                {
                    var chip = row[c];
                    chip.XYFocusLeft = c > 0 ? row[c - 1] : null;
                    chip.XYFocusRight = c < row.Count - 1 ? row[c + 1] : null;
                    chip.XYFocusUp = r > 0 ? Nearest(rows[r - 1], c, row.Count) : Target(above, c, row.Count);
                    if (r < rows.Count - 1) chip.XYFocusDown = Nearest(rows[r + 1], c, row.Count);
                    else chip.XYFocusDown = Target(below, c, row.Count);
                }
            }
        }

        /// <summary>A single element, or the nearest button of a chip row.</summary>
        private static DependencyObject Target(object to, int c, int width) =>
            to is List<Button> row ? Nearest(row, c, width) : to as DependencyObject;

        /// <summary>The button in <paramref name="row"/> under column <paramref name="c"/> of a row <paramref name="width"/> wide.</summary>
        private static Button Nearest(List<Button> row, int c, int width)
        {
            var i = width <= 1 ? 0 : (int)Math.Round((double)c * (row.Count - 1) / (width - 1));
            return row[Math.Max(0, Math.Min(row.Count - 1, i))];
        }

        private async void OverlaySizeChip_Click(object sender, RoutedEventArgs e)
        {
            var key = (sender as Button)?.Tag as string;
            if (string.IsNullOrEmpty(key) || key == _overlaySize) return;
            _overlaySize = key; // show it straight away; the refresh after the command confirms it
            RenderOverlayChoices();
            await RunCommandAsync("overlaySize", "value", key);
        }

        private async void OverlayPositionChip_Click(object sender, RoutedEventArgs e)
        {
            var key = (sender as Button)?.Tag as string;
            if (string.IsNullOrEmpty(key) || key == _overlayPosition) return;
            _overlayPosition = key;
            RenderOverlayChoices();
            await RunCommandAsync("overlayPosition", "value", key);
        }

        private async void Overlay_Toggled(object sender, RoutedEventArgs e)
        {
            if (_suppressOverlayEvent) return;
            ShowOverlayOptions(OverlaySwitch.IsOn);
            await RunCommandAsync("overlay", "on", OverlaySwitch.IsOn ? "true" : "false");
        }

        /// <summary>
        /// The widget's version line, and while updating: a progress bar (percentage while downloading, moving while
        /// installing) with the current stage, or the error and 重试 if it failed.
        /// </summary>
        private void RenderWidgetVersion(JsonObject widget)
        {
            var version = Json.Str(widget, "version");
            var update = Json.Str(widget, "update");
            var updating = Json.Bool(widget, "updating");
            var failed = Json.Bool(widget, "failed");
            var message = Json.Str(widget, "message");
            var percent = (int)Json.Num(widget, "percent");
            var hasUpdate = !string.IsNullOrEmpty(update);

            AppVersionText.Text = "版本 " + version;
            CheckUpdatesText.Text = hasUpdate ? "版本 " + update + " 可更新" : "已是最新 · 检查更新";

            WidgetUpdateBar.Visibility = updating ? Visibility.Visible : Visibility.Collapsed;
            WidgetUpdateBar.IsIndeterminate = updating && percent < 0;
            if (percent >= 0) WidgetUpdateBar.Value = percent;

            WidgetUpdateText.Text = message;
            WidgetUpdateText.Visibility = !string.IsNullOrEmpty(message) && (updating || failed || !hasUpdate)
                ? Visibility.Visible : Visibility.Collapsed;
            WidgetUpdateText.Foreground = (Brush)Application.Current.Resources[failed ? "WarnBrush" : "MutedBrush"];

            UpdateWidgetButton.Content = failed ? "重试" : "更新到 " + update;
            // While an update downloads the Update button hides. If it had controller focus, Windows would move focus
            // to the next button down the page and scroll there on every refresh, so hand focus to Check for updates,
            // right above it. That one stays enabled throughout (pressing it during an update just says "Updating...").
            var showUpdate = hasUpdate && !updating;
            if (!showUpdate && UpdateWidgetButton.Visibility == Visibility.Visible &&
                FocusManager.GetFocusedElement() == UpdateWidgetButton)
                CheckUpdatesButton.Focus(FocusState.Programmatic);
            UpdateWidgetButton.Visibility = showUpdate ? Visibility.Visible : Visibility.Collapsed;
            WidgetUpdatePanel.Visibility = WidgetUpdateBar.Visibility == Visibility.Visible ||
                                           WidgetUpdateText.Visibility == Visibility.Visible ||
                                           UpdateWidgetButton.Visibility == Visibility.Visible
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void SupportReport_Click(object sender, RoutedEventArgs e)
        {
            SupportReportText.Text = "正在生成报告…";
            try
            {
                await RunCommandAsync("supportReport", "exeDir", _exeDir ?? "", "gameName", GameName.Text ?? "",
                    "cardText", GameStatus.Text ?? "");
            }
            finally { SupportReportText.Text = "生成支持报告"; }
        }

        private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            CheckUpdatesText.Text = "检查中…";
            await RunCommandAsync("checkWidgetUpdate");
        }

        private async void UpdateWidget_Click(object sender, RoutedEventArgs e)
        {
            // Not disabled while it runs: a disabled button loses controller focus and the page scrolls away.
            // RunCommandAsync already ignores a second press while the first is running.
            await RunCommandAsync("updateWidget");
        }

        private async void AutoUpdate_Toggled(object sender, RoutedEventArgs e)
        {
            if (_suppressOverlayEvent) return;
            await RunCommandAsync("autoUpdate", "on", AutoUpdateSwitch.IsOn ? "true" : "false");
        }

        private async void Notify_Toggled(object sender, RoutedEventArgs e)
        {
            if (_suppressOverlayEvent) return;
            var on = NotifySwitch.IsOn;
            if (_notifyBusy)
            {
                _suppressOverlayEvent = true;
                NotifySwitch.IsOn = !on;
                _suppressOverlayEvent = false;
                return;
            }
            _notifyBusy = true;
            try
            {
                // Change the host first: only after that succeeds is it right to change the startup task too.
                var result = await RunCommandAsync("notify", "on", on ? "true" : "false");
                if (result == null || !Json.Bool(result, "ok"))
                {
                    _suppressOverlayEvent = true;
                    NotifySwitch.IsOn = !on;
                    _suppressOverlayEvent = false;
                    return;
                }

                // The watcher starts with Windows through the package's startup task.
                var note = "";
                try
                {
                    var task = await StartupTask.GetAsync("FSR41LiteWatcher");
                    if (on)
                    {
                        var state = await task.RequestEnableAsync();
                        if (state == StartupTaskState.DisabledByUser || state == StartupTaskState.DisabledByPolicy)
                            note = " Windows 把这个开机启动项关了：请到「任务管理器 → 启动应用」里打开「OptiScaler notifications」。";
                    }
                    else
                    {
                        task.Disable();
                    }
                }
                catch (Exception)
                {
                    // Notifications still work this session through the running helper.
                }
                if (note.Length > 0) StatusText.Text += note;
            }
            finally { _notifyBusy = false; }
        }

        private async void Uninstall_Click(object sender, RoutedEventArgs e)
        {
            var games = _installedCount == 1 ? "1 个游戏" : _installedCount + " 个游戏";
            var dialog = new ContentDialog
            {
                Title = "卸载 OptiScaler？",
                Content = _installedCount > 0
                    ? "这会从 " + games + " 移除 OptiScaler，并把它们的文件夹恢复原样。" +
                      "随后会打开 Windows 设置，你可以在那里卸载小组件。"
                    : "会打开 Windows 设置，你可以在那里卸载小组件。",
                PrimaryButtonText = "卸载",
                CloseButtonText = "取消",
                            };
            UseRedPrimaryButton(dialog);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            var result = await RunCommandAsync("removeAll");
            if (result == null || !Json.Bool(result, "readyToUninstall")) return; // a running game was skipped; message says which

            // Windows' own page for this app, with its 卸载 button.
            await Launcher.LaunchUriAsync(new Uri("ms-settings:appsfeatures-app?" + Package.Current.Id.FamilyName));
        }

        private async void Import_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads };
            picker.FileTypeFilter.Add(".7z");
            picker.FileTypeFilter.Add(".zip");
            picker.FileTypeFilter.Add(".dll");

            var files = await picker.PickMultipleFilesAsync();
            if (files == null || files.Count == 0) return;

            // Copy into the package's temp folder, which the helper can read.
            var paths = new List<string>();
            foreach (var file in files)
            {
                var copy = await file.CopyAsync(ApplicationData.Current.TemporaryFolder, file.Name, NameCollisionOption.ReplaceExisting);
                paths.Add(copy.Path);
            }
            var joined = string.Join("\n", paths);

            var result = await RunCommandAsync("import", "paths", joined);
            if (result != null && Json.Bool(result, "needsConfirm"))
            {
                var dialog = new ContentDialog
                {
                    Title = "导入这些文件？",
                    Content = Json.Str(result, "message"),
                    PrimaryButtonText = "仍然导入",
                    CloseButtonText = "取消",
                    DefaultButton = ContentDialogButton.Close,
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                    await RunCommandAsync("import", "paths", joined, "allowUnverified", "true");
            }
        }

        /// <summary>Sends a command, shows its message, and refreshes the view.</summary>
        /// <summary>
        /// Lets the helper know the widget was just opened, so it looks for a newer widget release (at most every 30
        /// minutes). Silent: no status message, and a failure doesn't matter.
        /// </summary>
        private static async Task TellHelperWidgetOpenedAsync()
        {
            try { await HostClient.SendAsync("widgetOpened"); }
            catch (Exception) { }
        }

        private async Task<JsonObject> RunCommandAsync(string cmd, params string[] pairs)
        {
            if (_busy) return null;
            _stateSeq++; // invalidate any state response still in flight
            _busy = true;

            // Disabling the buttons takes focus away from the one just pressed, and Windows scrolls to wherever focus
            // lands next (with a controller, often the bottom of the widget). Hold the scroll position and give focus
            // back afterwards.
            var focused = FocusManager.GetFocusedElement() as Control;
            // A dropdown choice fires while focus is still on the item in its list, which closes right after. Give focus
            // back to the dropdown itself, or it lands nowhere and the D-pad shows no highlight until Game Bar reopens.
            var focusState = focused?.FocusState ?? FocusState.Programmatic;
            if (focused is ComboBoxItem item)
            {
                focused = ItemsControl.ItemsControlFromItemContainer(item) as Control;
                focusState = FocusState.Keyboard;
            }
            var scroll = PageScroll.VerticalOffset;
            SetButtonsEnabled(false);
            StatusText.Text = "处理中…";
            JsonObject result = null;
            try
            {
                result = await HostClient.SendAsync(cmd, pairs);
                StatusText.Text = Json.Str(result, "message");
            }
            finally
            {
                _busy = false;
                SetButtonsEnabled(true);
            }

            var message = StatusText.Text;
            await RefreshAsync(quiet: true);
            StatusText.Text = message;

            // Keyboard focus (the D-pad's) shows the highlight; programmatic focus doesn't, so keep whichever it was.
            if (focused != null && focused.IsEnabled && focused.Visibility == Visibility.Visible)
                focused.Focus(focusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic);
            PageScroll.ChangeView(null, scroll, null, disableAnimation: true);
            return result;
        }

        /// <summary>While a command runs, ignore the scroll jumps that come from focus moving off disabled buttons.</summary>
        private void PageScroll_BringIntoViewRequested(UIElement sender, BringIntoViewRequestedEventArgs args)
        {
            if (_busy) args.Handled = true;
        }

        private void SetButtonsEnabled(bool on)
        {
            RefreshButton.IsEnabled = on;
            ImportButton.IsEnabled = on;
            OverlaySwitch.IsEnabled = on;
            OverlaySizeChips.IsHitTestVisible = on;
            OverlayPositionChips.IsHitTestVisible = on;
            NotifySwitch.IsEnabled = on;
            AutoUpdateSwitch.IsEnabled = on;
            OptiVersionCombo.IsEnabled = on;
            AddOptiVersionButton.IsEnabled = on;
            LoaderCombo.IsEnabled = on;
            PresetUpscalerCombo.IsEnabled = on;
            PresetFsr4Combo.IsEnabled = on;
            PresetFrameGenCombo.IsEnabled = on;
            PresetOptiPatcherCombo.IsEnabled = on;
            PickGameButton.IsEnabled = on;
            UninstallButton.IsEnabled = on;
            ScaleChips.IsHitTestVisible = on;
            ExperimentalBody.IsHitTestVisible = on;
            ReinstallButton.IsEnabled = on && _gameInstalled && _deviceSupported && _setupReady;
            ExitUninstallButton.IsEnabled = on;
            SwitchLoaderButton.IsEnabled = on;
            CheckUpdatesButton.IsEnabled = on;
            UpdateAllButton.IsEnabled = on;
            InstalledList.IsHitTestVisible = on;
            if (!on) PrimaryButton.IsEnabled = false;
        }

        private async Task RunOnUi(Func<Task> action)
        {
            var tcs = new TaskCompletionSource<bool>();
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                try { await action(); tcs.TrySetResult(true); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            });
            await tcs.Task;
        }
        /// <summary>
        /// Makes the dialog's 卸载 button the default and ROG red. The default button takes the accent colour, which
        /// had highlighted 取消 instead; the accent brushes are overridden on the dialog itself.
        /// </summary>
        private static void UseRedPrimaryButton(ContentDialog dialog, bool makeDefault = true)
        {
            if (makeDefault) dialog.DefaultButton = ContentDialogButton.Primary;
            var red = Color.FromArgb(255, 0xE5, 0x00, 0x07);
            dialog.Resources["AccentButtonBackground"] = new SolidColorBrush(red);
            dialog.Resources["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(Color.FromArgb(255, 0xFF, 0x1A, 0x22));
            dialog.Resources["AccentButtonBackgroundPressed"] = new SolidColorBrush(Color.FromArgb(255, 0xB8, 0x00, 0x06));
            dialog.Resources["AccentButtonForeground"] = new SolidColorBrush(Colors.White);
            dialog.Resources["AccentButtonForegroundPointerOver"] = new SolidColorBrush(Colors.White);
            dialog.Resources["AccentButtonForegroundPressed"] = new SolidColorBrush(Colors.White);
            dialog.Resources["AccentButtonBorderBrush"] = new SolidColorBrush(red);
            dialog.Resources["AccentButtonBorderBrushPointerOver"] = new SolidColorBrush(Colors.Transparent);
            dialog.Resources["AccentButtonBorderBrushPressed"] = new SolidColorBrush(Colors.Transparent);
        }
    }
}
