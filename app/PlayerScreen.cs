using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using VNdev.Core.Io;
using VNdev.Core.Model;

namespace VNdev.App;

/// <summary>
/// Chặng 6 — bộ thông dịch chạy truyện. Đi qua <see cref="StoryGraph"/> đúng
/// như bộ kiểm tra ở <c>VNdev.Core.Validation</c> đã xác nhận là hợp lệ, xử
/// lý biến/điều kiện, hiện cảnh/hộp thoại/lựa chọn/kết thúc.
/// </summary>
/// <remarks>
/// Bộ dịch nằm ở tầng Godot chứ không phải VNdev.Core: nó cần vẽ hình, phát
/// nhạc — những việc chỉ engine làm được. Core chỉ cấp dữ liệu đã được xác
/// nhận hợp lệ; đây là "engine" mà nguyên tắc "canvas là game thật" nói tới.
/// </remarks>
public partial class PlayerScreen : Control
{
    private readonly LoadedProject _loaded;
    private readonly string _projectDir;
    private readonly Action _onClose;

    private Dictionary<string, VarValue> _vars = new();
    private StoryGraph _graph = null!;
    private StoryNode? _currentNode;
    private SceneNode? _currentSceneNode;
    private SceneData? _currentScene;
    private int _lineIndex;
    private bool _typing;
    private float _typeProgress;

    private StageView _stage = null!;
    private bool _firstScene = true;
    private string? _bgmSrc;
    private Control _overlay = null!;
    private PanelContainer _textBox = null!;
    private Label _speakerLabel = null!;
    private RichTextLabel _textLabel = null!;
    private VBoxContainer _choiceBox = null!;
    private PanelContainer _endingPanel = null!;
    private Label _endingLabel = null!;

    private AudioStreamPlayer _bgmPlayer = null!;
    private AudioStreamPlayer _sfxPlayer = null!;

    public PlayerScreen(LoadedProject loaded, string projectDir, Action onClose)
    {
        _loaded = loaded;
        _projectDir = projectDir;
        _onClose = onClose;
    }

    private Button _closeButton = null!;
    private HBoxContainer _topRow = null!;

    private SaveStore _saves = null!;
    private PanelContainer _slotPanel = null!;
    private Label _slotTitle = null!;
    private GridContainer _slotGrid = null!;
    private bool _slotSaving;
    /// <summary>Ô đã có bản lưu vừa bấm một lần — bấm lần nữa mới ghi đè.</summary>
    private string? _armedSlot;
    private string _saveDir = "";
    /// <summary>Ảnh sân khấu chụp lúc mở bảng lưu — chụp lúc bấm ô thì dính cả bảng ô lưu vào ảnh.</summary>
    private Image? _pendingThumb;

    private ProgressStore _progressStore = null!;
    private PlayerProgress _progress = new();
    private PanelContainer _collectionPanel = null!;
    private VBoxContainer _collectionBox = null!;
    private TextureRect _cgViewer = null!;
    private TextureRect _endingCg = null!;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;

        // Nền đặc: editor mờ mờ phía sau làm rối mắt khi đang xem như người chơi.
        var dim = new ColorRect { Color = Palette.Bg };
        dim.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(dim);

        // Khung chơi thử chiếm gần trọn cửa sổ thay vì cỡ cố định: xem thử là
        // để thấy đúng thứ người chơi thấy, khung nhỏ thì không đánh giá được
        // ảnh nền và nhân vật trông ra sao.
        var margin = new MarginContainer();
        margin.SetAnchorsPreset(LayoutPreset.FullRect);
        foreach (var side in new[] { "left", "right", "top", "bottom" }) margin.AddThemeConstantOverride($"margin_{side}", 16);
        AddChild(margin);

        var frameHolder = new VBoxContainer();
        frameHolder.AddThemeConstantOverride("separation", 8);
        margin.AddChild(frameHolder);

        var topRow = _topRow = new HBoxContainer();
        var title = new Label { Text = "▶  Chơi thử" };
        title.AddThemeColorOverride("font_color", Palette.Ok);
        topRow.AddChild(title);
        var hint = new Label
        {
            Text = "Click, Space hoặc Enter để sang dòng  ·  1–9 chọn phương án  ·  F5 lưu nhanh  ·  F9 tải nhanh  ·  Esc để thoát",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        hint.AddThemeColorOverride("font_color", Palette.Text3);
        hint.AddThemeFontSizeOverride("font_size", 12);
        topRow.AddChild(hint);
        var saveButton = new Button { Text = "Lưu…", FocusMode = FocusModeEnum.None, TooltipText = "Lưu vào một ô (F5: lưu nhanh)" };
        saveButton.Pressed += () => OpenSlotPanel(saving: true);
        topRow.AddChild(saveButton);
        var loadButton = new Button { Text = "Tải…", FocusMode = FocusModeEnum.None, TooltipText = "Chơi tiếp từ một ô đã lưu (F9: tải nhanh)" };
        loadButton.Pressed += () => OpenSlotPanel(saving: false);
        topRow.AddChild(loadButton);
        var collectionButton = new Button { Text = "Bộ sưu tập…", FocusMode = FocusModeEnum.None, TooltipText = "Các kết thúc và ảnh CG đã mở khoá" };
        collectionButton.Pressed += OpenCollection;
        topRow.AddChild(collectionButton);
        _closeButton = new Button { Text = "✕ Đóng  (Esc)", FocusMode = FocusModeEnum.None };
        _closeButton.Pressed += () => _onClose();
        topRow.AddChild(_closeButton);
        frameHolder.AddChild(topRow);

        var aspect = new AspectRatioContainer
        {
            Ratio = (float)_loaded.Project.Resolution.Width / Math.Max(1, _loaded.Project.Resolution.Height),
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        frameHolder.AddChild(aspect);

        _stage = new StageView(_loaded, _projectDir);
        aspect.AddChild(_stage);
        _stage.Resized += OnStageResized;
        _stage.TransitionFinished += OnTransitionFinished;

        // Lớp phủ tách riêng khỏi _stage: StageView vẽ lại nền/nhân vật mỗi
        // khi sang dòng mới, xoá sạch con của nó — hộp
        // thoại, lựa chọn, màn kết thúc phải sống ở chỗ khác thì mới không bị
        // xoá theo. AspectRatioContainer canh cả hai lớp đúng cùng một khung
        // 16:9 nên chúng luôn khớp pixel với sân khấu bên dưới.
        _overlay = new Control { MouseFilter = MouseFilterEnum.Ignore };
        aspect.AddChild(_overlay);

        BuildTextBox();
        BuildChoiceBox();
        BuildEndingPanel();
        BuildSlotPanel();
        BuildCollectionPanel();

        // Bản lưu nằm trong thư mục dữ liệu của app trên máy này, tách theo id dự
        // án — không nằm trong thư mục dự án (xem SaveStore vì sao).
        var projectKey = string.IsNullOrEmpty(_loaded.Project.Id) ? "du_an" : _loaded.Project.Id;
        _saveDir = Path.Combine(OS.GetUserDataDir(), "saves", projectKey);
        var saveFs = new DiskFileSystem(_saveDir);
        _saves = new SaveStore(saveFs);
        _progressStore = new ProgressStore(saveFs);
        _progress = _progressStore.Read();

        _bgmPlayer = new AudioStreamPlayer();
        _sfxPlayer = new AudioStreamPlayer();
        AddChild(_bgmPlayer);
        AddChild(_sfxPlayer);

        Start();
    }

    private void OnStageResized()
    {
        var h = _stage.Size.Y;
        if (h <= 0) return;
        // Cỡ chữ theo tỉ lệ khung, như game thật chạy toàn màn hình.
        _speakerLabel.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(h * 0.036f));
        _textLabel.AddThemeFontSizeOverride("normal_font_size", Mathf.RoundToInt(h * 0.032f));
        foreach (var child in _choiceBox.GetChildren().OfType<Control>())
        {
            child.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(h * 0.03f));
        }
        _endingLabel.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(h * 0.05f));
    }

    /// <summary>Hộp thoại chờ chuyển cảnh xong mới hiện, như game thật.</summary>
    private void OnTransitionFinished()
    {
        if (_currentScene is null || _choiceBox.Visible || _endingPanel.Visible) return;
        if (_lineIndex < _currentScene.Lines.Count) _textBox.Visible = true;
    }

    public override void _Process(double delta)
    {
        if (!_typing || _stage.TransitionRunning) return;

        var speed = _loaded.Project.Text.TypewriterSpeed;
        if (speed <= 0)
        {
            _typeProgress = 1f;
        }
        else
        {
            var totalChars = _textLabel.GetParsedText().Length;
            if (totalChars == 0) totalChars = 1;
            _typeProgress += (float)(delta * speed) / totalChars;
        }

        if (_typeProgress >= 1f)
        {
            _typeProgress = 1f;
            _typing = false;
        }
        _textLabel.VisibleRatio = _typeProgress;
    }

    /// <summary>
    /// Bắt click và phím ngay ở _Input, trước mọi control khác.
    /// </summary>
    /// <remarks>
    /// Trước đây click gắn vào lớp sân khấu nằm dưới cùng, nên hộp thoại và ảnh
    /// nền đè lên trên chặn mất; Space/Enter thì bị ô đang có focus ở editor
    /// phía sau (đồ thị, nút) nuốt trước. Kết quả là kẹt ở dòng đầu tiên. Bắt ở
    /// đây thì không gì chen ngang được — trừ nút lựa chọn và nút Đóng, phải để
    /// chúng tự nhận click.
    /// </remarks>
    public override void _Input(InputEvent ev)
    {
        if (!IsVisibleInTree()) return;

        if (ev is InputEventKey { Pressed: true } key)
        {
            if (_collectionPanel.Visible)
            {
                if (!key.Echo && key.Keycode == Key.Escape)
                {
                    if (_cgViewer.Visible) _cgViewer.Visible = false;
                    else CloseCollection();
                }
                GetViewport().SetInputAsHandled();
                return;
            }

            if (_slotPanel.Visible)
            {
                if (key.Keycode == Key.Escape) CloseSlotPanel();
                GetViewport().SetInputAsHandled();
                return;
            }

            if (!key.Echo && key.Keycode == Key.F5)
            {
                QuickSave();
                GetViewport().SetInputAsHandled();
                return;
            }
            if (!key.Echo && key.Keycode == Key.F9)
            {
                QuickLoad();
                GetViewport().SetInputAsHandled();
                return;
            }

            if (key.Keycode == Key.Escape)
            {
                _onClose();
                GetViewport().SetInputAsHandled();
                return;
            }

            if (_choiceBox.Visible)
            {
                var index = (int)key.Keycode - (int)Key.Key1;
                var buttons = _choiceBox.GetChildren().OfType<Button>().ToList();
                if (index >= 0 && index < buttons.Count) buttons[index].EmitSignal(BaseButton.SignalName.Pressed);
            }
            else if (!key.Echo && key.Keycode is Key.Space or Key.Enter or Key.KpEnter or Key.Right or Key.Pagedown)
            {
                Advance();
            }
            // Chặn mọi phím, để phím tắt của editor phía sau (Ctrl+Z, Delete…)
            // không sửa dự án trong lúc đang chơi thử.
            GetViewport().SetInputAsHandled();
            return;
        }

        if (ev is InputEventMouseButton { Pressed: true } mouse)
        {
            if (_choiceBox.Visible || _endingPanel.Visible || _slotPanel.Visible || _collectionPanel.Visible) return;
            if (_topRow.GetGlobalRect().HasPoint(mouse.Position)) return;

            if (mouse.ButtonIndex is MouseButton.Left or MouseButton.WheelDown)
            {
                Advance();
                GetViewport().SetInputAsHandled();
            }
        }
    }

    private void Advance()
    {
        if (_choiceBox.Visible || _endingPanel.Visible || _slotPanel.Visible) return;

        // Bấm giữa lúc chuyển cảnh là tua cho xong, chưa sang dòng — không thì
        // người chơi bấm vội sẽ lỡ mất câu đầu của cảnh mới.
        if (_stage.TransitionRunning)
        {
            _stage.SkipAnimations();
            return;
        }

        if (_typing)
        {
            _typing = false;
            _typeProgress = 1f;
            _textLabel.VisibleRatio = 1f;
            return;
        }

        _lineIndex++;
        ShowLine(drawStage: true);
    }

    // ---------- vòng lặp thông dịch ----------

    private void Start()
    {
        _vars = _loaded.Project.Variables.ToDictionary(v => v.Id, v => v.Initial);
        var firstGraphId = _loaded.Project.Graphs.FirstOrDefault();
        if (firstGraphId is null || !_loaded.Graphs.TryGetValue(firstGraphId, out var graph))
        {
            ShowStopped("Dự án chưa có chương nào để chơi thử.");
            return;
        }
        _graph = graph;
        GoToNode(_graph.Entry);
    }

    private void GoToNode(string? id)
    {
        if (id is null)
        {
            ShowStopped("Nhánh này chưa nối tới đâu cả — bảng lỗi ở Cốt truyện sẽ chỉ đúng chỗ.");
            return;
        }

        var node = _graph.Find(id);
        if (node is null)
        {
            ShowStopped($"Không tìm thấy node \"{id}\".");
            return;
        }

        if (node is SceneNode or ChoiceNode or EndingNode) _currentNode = node;

        switch (node)
        {
            case SceneNode scene: EnterScene(scene); break;
            case ChoiceNode choice: ShowChoice(choice); break;
            case ConditionNode condition: GoToNode(Eval(condition.Condition) ? condition.WhenTrue : condition.WhenFalse); break;
            case VariableNode variable:
                foreach (var effect in variable.Effects) Apply(effect);
                GoToNode(variable.Next);
                break;
            case JumpNode jump: GoToNode(jump.Target); break;
            case EndingNode ending: ShowEnding(ending); break;
            default: ShowStopped("Gặp một node không chạy được (ghi chú)."); break;
        }
    }

    /// <param name="startLine">Khác 0 khi tải bản lưu giữa cảnh.</param>
    /// <param name="transition">Thay chuyển cảnh của cảnh — tải bản lưu thì luôn hiện dần từ màn đen.</param>
    private void EnterScene(SceneNode sceneNode, int startLine = 0, Transition? transition = null)
    {
        if (!_loaded.Scenes.TryGetValue(sceneNode.Scene, out var scene))
        {
            ShowStopped($"Thiếu file cảnh \"{sceneNode.Scene}\".");
            return;
        }

        _currentSceneNode = sceneNode;
        _currentScene = scene;
        _lineIndex = startLine;

        PlayBgm(scene.Bgm);

        // Cảnh không có dòng nào thì đi tiếp luôn, không chuyển cảnh vào một
        // khung người chơi chưa kịp thấy đã rời.
        if (scene.Lines.Count == 0)
        {
            GoToNode(sceneNode.Next);
            return;
        }

        _stage.ShowScene(scene, startLine, transition ?? scene.BackgroundTransition, fromBlack: _firstScene);
        _firstScene = false;
        ShowLine(drawStage: false);
    }

    /// <summary>
    /// Đổi nhạc nền theo cảnh. Cảnh sau dùng cùng bài thì để nhạc chạy tiếp —
    /// phát lại từ đầu mỗi lần sang cảnh nghe rất giật.
    /// </summary>
    private void PlayBgm(AudioCue? cue)
    {
        if (string.IsNullOrEmpty(cue?.Src))
        {
            _bgmPlayer.Stop();
            _bgmSrc = null;
            return;
        }

        var target = Mathf.LinearToDb(_loaded.Project.Audio.BgmVolume * (cue.Volume ?? 1f));
        if (cue.Src == _bgmSrc && _bgmPlayer.Playing)
        {
            _bgmPlayer.VolumeDb = target;
            return;
        }

        var stream = StageRenderer.LoadAudio(Path.Combine(_projectDir, cue.Src));
        if (stream is null) return;
        _bgmSrc = cue.Src;
        _bgmPlayer.Stream = stream;
        if (cue.FadeIn is > 0)
        {
            _bgmPlayer.VolumeDb = -40f;
            CreateTween().TweenProperty(_bgmPlayer, "volume_db", target, cue.FadeIn.Value);
        }
        else
        {
            _bgmPlayer.VolumeDb = target;
        }
        _bgmPlayer.Play();
    }

    private void ShowLine(bool drawStage)
    {
        if (_currentScene is null || _currentSceneNode is null) return;

        if (_lineIndex >= _currentScene.Lines.Count)
        {
            GoToNode(_currentSceneNode.Next);
            return;
        }

        var line = _currentScene.Lines[_lineIndex];
        var locale = _loaded.Project.PrimaryLocale;

        if (drawStage) _stage.ShowLine(_lineIndex, animate: true);

        _textBox.Visible = !_stage.TransitionRunning;
        if (line.Speaker is not null && _loaded.Characters.TryGetValue(line.Speaker, out var speaker))
        {
            _speakerLabel.Visible = true;
            _speakerLabel.Text = speaker.DisplayName[locale] ?? line.Speaker;
            _speakerLabel.AddThemeColorOverride("font_color", Color.FromHtml(speaker.Color));
        }
        else
        {
            _speakerLabel.Visible = false;
        }

        _textLabel.Text = line.Text[locale] ?? "";
        _typeProgress = 0f;
        _typing = true;
        _textLabel.VisibleRatio = 0f;

        if (!string.IsNullOrEmpty(line.Sfx))
        {
            var stream = StageRenderer.LoadAudio(Path.Combine(_projectDir, line.Sfx));
            if (stream is not null)
            {
                _sfxPlayer.Stream = stream;
                _sfxPlayer.VolumeDb = Mathf.LinearToDb(_loaded.Project.Audio.SfxVolume);
                _sfxPlayer.Play();
            }
        }
    }

    private void ShowChoice(ChoiceNode choice)
    {
        _textBox.Visible = false;
        _choiceBox.Visible = true;
        // Gỡ hẳn nút cũ ngay (không chỉ QueueFree) để đánh số phương án mới từ 1.
        foreach (var child in _choiceBox.GetChildren())
        {
            _choiceBox.RemoveChild(child);
            child.QueueFree();
        }

        var locale = _loaded.Project.PrimaryLocale;
        var prompt = new Label { Text = choice.Prompt?[locale] ?? "", HorizontalAlignment = HorizontalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        prompt.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(Math.Max(15f, _stage.Size.Y * 0.034f)));
        prompt.AddThemeColorOverride("font_color", Palette.Text);
        _choiceBox.AddChild(prompt);

        foreach (var option in choice.Options)
        {
            if (option.ShowIf is not null && !Eval(option.ShowIf)) continue;

            var number = _choiceBox.GetChildCount();
            var btn = new Button { Text = $"{number}.  {option.Text[locale] ?? option.Id}", FocusMode = FocusModeEnum.None };
            btn.AddThemeFontSizeOverride("font_size", Mathf.RoundToInt(Math.Max(14f, _stage.Size.Y * 0.03f)));
            btn.Pressed += () =>
            {
                foreach (var effect in option.Effects) Apply(effect);
                _choiceBox.Visible = false;
                GoToNode(option.Next);
            };
            _choiceBox.AddChild(btn);
        }
    }

    private void ShowEnding(EndingNode ending)
    {
        _textBox.Visible = false;
        _choiceBox.Visible = false;
        _bgmPlayer.Stop();
        _bgmSrc = null;

        if (!string.IsNullOrEmpty(ending.Cg)) _endingCg.Texture = StageRenderer.LoadTexture(Path.Combine(_projectDir, ending.Cg));
        else _endingCg.Texture = null;

        _endingPanel.Visible = true;
        _endingLabel.Text = $"★ {ending.Name[_loaded.Project.PrimaryLocale] ?? ending.DisplayName}";

        if (!_progress.Unlock(_graph.Id, ending.Id, DateTimeOffset.Now)) return;
        try
        {
            _progressStore.Write(_progress);
            ToastLayer.Show("Đã mở khoá kết thúc mới — xem trong Bộ sưu tập", ToastLayer.Kind.Ok);
        }
        catch (Exception ex)
        {
            ToastLayer.Show($"Không ghi được tiến độ: {ex.Message}", ToastLayer.Kind.Error);
        }
    }

    private void ShowStopped(string message)
    {
        _currentNode = null;
        _textBox.Visible = true;
        _speakerLabel.Visible = false;
        _textLabel.Text = message;
        _typing = false;
        _textLabel.VisibleRatio = 1f;
    }

    // ---------- lưu / tải ----------

    /// <summary>
    /// Chỉ lưu được khi đang đứng ở một chỗ chạy tiếp được: giữa cảnh hoặc lúc
    /// chọn phương án. Màn kết thúc và lúc truyện dừng vì lỗi thì không — tải
    /// lên một chỗ cụt chẳng để làm gì.
    /// </summary>
    private bool CanSave => _currentNode is SceneNode or ChoiceNode && !_endingPanel.Visible;

    private SaveGame Snapshot()
    {
        var locale = _loaded.Project.PrimaryLocale;
        string? preview = _currentNode switch
        {
            ChoiceNode choice => choice.Prompt?[locale] is { Length: > 0 } p ? p : "(đang chọn phương án)",
            _ when _currentScene is not null && _lineIndex < _currentScene.Lines.Count => _currentScene.Lines[_lineIndex].Text[locale],
            _ => null,
        };

        return new SaveGame
        {
            SavedAt = DateTimeOffset.Now,
            Graph = _graph.Id,
            Node = _currentNode!.Id,
            Scene = _currentSceneNode?.Id,
            Line = _lineIndex,
            Variables = new Dictionary<string, VarValue>(_vars),
            Preview = preview,
        };
    }

    private bool TrySave(string slot, Image? thumb = null)
    {
        if (!CanSave)
        {
            ToastLayer.Show("Chỗ này chưa lưu được — chỉ lưu được giữa cảnh hoặc lúc đang chọn.", ToastLayer.Kind.Error);
            return false;
        }
        try
        {
            _saves.Write(slot, Snapshot());
            WriteThumb(slot, thumb ?? CaptureStage());
            return true;
        }
        catch (Exception ex)
        {
            ToastLayer.Show($"Không ghi được bản lưu: {ex.Message}", ToastLayer.Kind.Error);
            return false;
        }
    }

    // Ảnh thu nhỏ là file PNG nằm cạnh bản lưu chứ không nhét vào JSON: lõi chỉ
    // đọc ghi chữ qua IFileSystem, và ảnh mất thì ô lưu vẫn dùng được bình thường.
    private string ThumbPath(string slot) => Path.Combine(_saveDir, $"{slot}.thumb.png");

    /// <summary>Chụp đúng khung sân khấu (kèm hộp thoại) đang hiện, thu về cỡ nhỏ.</summary>
    private Image? CaptureStage()
    {
        var full = GetViewport().GetTexture()?.GetImage();
        if (full is null || full.IsEmpty()) return null;

        var rect = (Rect2I)_stage.GetGlobalRect();
        rect = rect.Intersection(new Rect2I(Vector2I.Zero, full.GetSize()));
        if (rect.Size.X <= 0 || rect.Size.Y <= 0) return null;

        var image = full.GetRegion(rect);
        const int width = 320;
        image.Resize(width, Math.Max(1, width * rect.Size.Y / rect.Size.X), Image.Interpolation.Bilinear);
        return image;
    }

    private void WriteThumb(string slot, Image? image)
    {
        var path = ThumbPath(slot);
        // Không chụp được thì xoá ảnh cũ, để ô lưu không hiện cảnh của lần lưu trước.
        if (image is null)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        Directory.CreateDirectory(_saveDir);
        image.SavePng(path);
    }

    private ImageTexture? LoadThumb(string slot)
        => File.Exists(ThumbPath(slot)) ? StageRenderer.LoadTexture(ThumbPath(slot)) : null;

    private void QuickSave()
    {
        if (TrySave(SaveStore.QuickSlot)) ToastLayer.Show("Đã lưu nhanh  (F9 để tải lại)", ToastLayer.Kind.Ok);
    }

    private void QuickLoad()
    {
        var save = _saves.Read(SaveStore.QuickSlot);
        if (save is null)
        {
            ToastLayer.Show("Chưa có bản lưu nhanh — bấm F5 để lưu.", ToastLayer.Kind.Info);
            return;
        }
        Restore(save);
    }

    private void Restore(SaveGame save)
    {
        var r = save.Resolve(_loaded);
        if (!r.Ok)
        {
            ToastLayer.Show(r.Error!, ToastLayer.Kind.Error);
            return;
        }

        CloseSlotPanel();
        CloseCollection();
        _choiceBox.Visible = false;
        _endingPanel.Visible = false;
        _stage.SkipAnimations();
        _vars = r.Variables;
        _graph = r.Graph!;
        _firstScene = true;
        var fade = new Transition { Type = TransitionType.Fade, Duration = 0.4f };

        if (r.Node is SceneNode sceneNode)
        {
            _currentNode = sceneNode;
            EnterScene(sceneNode, r.Line, fade);
        }
        else
        {
            // Lưu lúc đang chọn: dựng lại cảnh nền ở dòng cuối người chơi đã thấy,
            // rồi mới hiện các phương án đè lên, như lúc lưu.
            if (r.Backdrop is not null)
            {
                var scene = _loaded.Scenes[r.Backdrop.Scene];
                _currentSceneNode = r.Backdrop;
                _currentScene = scene;
                _lineIndex = scene.Lines.Count;
                PlayBgm(scene.Bgm);
                _stage.ShowScene(scene, r.Line, fade, fromBlack: true);
            }
            else
            {
                _currentSceneNode = null;
                _currentScene = null;
                PlayBgm(null);
                _stage.ShowScene(null, -1);
            }
            _firstScene = false;
            _textBox.Visible = false;
            GoToNode(r.Node!.Id);
        }
        ToastLayer.Show($"Đã tải bản lưu lúc {save.SavedAt.ToLocalTime():HH:mm dd/MM}", ToastLayer.Kind.Ok);
    }

    private void OpenSlotPanel(bool saving)
    {
        if (saving && !CanSave)
        {
            ToastLayer.Show("Chỗ này chưa lưu được — chỉ lưu được giữa cảnh hoặc lúc đang chọn.", ToastLayer.Kind.Error);
            return;
        }
        CloseCollection();
        _slotSaving = saving;
        _armedSlot = null;
        _pendingThumb = saving ? CaptureStage() : null;
        _slotTitle.Text = saving ? "Lưu vào ô nào?" : "Chơi tiếp từ ô nào?";
        RebuildSlots();
        _slotPanel.Visible = true;
    }

    private void CloseSlotPanel()
    {
        _slotPanel.Visible = false;
        _pendingThumb = null;
        _armedSlot = null;
    }

    private void RebuildSlots()
    {
        foreach (var child in _slotGrid.GetChildren())
        {
            _slotGrid.RemoveChild(child);
            child.QueueFree();
        }

        var fontSize = Mathf.RoundToInt(Math.Max(12f, _stage.Size.Y * 0.022f));
        foreach (var slot in SaveStore.NumberedSlots.Prepend(SaveStore.QuickSlot))
        {
            var save = _saves.Read(slot);
            var name = slot == SaveStore.QuickSlot ? "Lưu nhanh" : $"Ô {slot}";
            string text;
            if (_armedSlot == slot) text = $"{name}\nBấm lần nữa\nđể ghi đè";
            else if (save is null) text = $"{name}\n(trống)\n ";
            else text = $"{name}\n{save.SavedAt.ToLocalTime():dd/MM  HH:mm}\n{Shorten(save.Preview)}";

            var btn = new Button
            {
                Text = text,
                FocusMode = FocusModeEnum.None,
                ClipText = true,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, fontSize * 5),
                // Đang tải thì ô trống không bấm được; lưu nhanh chỉ ghi bằng F5
                // để ô đó luôn là "lần F5 gần nhất", không lẫn với lưu tay.
                Disabled = _slotSaving ? slot == SaveStore.QuickSlot : save is null,
                TooltipText = save?.Preview ?? "",
                Icon = save is null ? null : LoadThumb(slot),
                ExpandIcon = true,
                IconAlignment = HorizontalAlignment.Center,
                VerticalIconAlignment = VerticalAlignment.Top,
            };
            if (btn.Icon is not null) btn.CustomMinimumSize = new Vector2(0, fontSize * 12);
            btn.AddThemeFontSizeOverride("font_size", fontSize);
            if (_armedSlot == slot) btn.AddThemeColorOverride("font_color", Palette.Warn);
            btn.Pressed += () => OnSlotPressed(slot, save);
            _slotGrid.AddChild(btn);
        }
    }

    private void OnSlotPressed(string slot, SaveGame? existing)
    {
        if (!_slotSaving)
        {
            if (existing is not null) Restore(existing);
            return;
        }

        // Ghi đè một ô cũ phải bấm hai lần: lỡ tay một cái là mất chỗ đã chơi tới.
        if (existing is not null && _armedSlot != slot)
        {
            _armedSlot = slot;
            RebuildSlots();
            return;
        }
        if (TrySave(slot, _pendingThumb))
        {
            CloseSlotPanel();
            ToastLayer.Show(slot == SaveStore.QuickSlot ? "Đã lưu nhanh" : $"Đã lưu vào ô {slot}", ToastLayer.Kind.Ok);
        }
    }

    private static string Shorten(string? text)
    {
        if (string.IsNullOrEmpty(text)) return " ";
        var oneLine = text.ReplaceLineEndings(" ");
        return oneLine.Length <= 26 ? oneLine : oneLine[..25] + "…";
    }

    // ---------- bộ sưu tập: kết thúc và CG ----------

    private void OpenCollection()
    {
        CloseSlotPanel();
        _cgViewer.Visible = false;
        RebuildCollection();
        _collectionPanel.Visible = true;
    }

    private void CloseCollection()
    {
        _cgViewer.Visible = false;
        _collectionPanel.Visible = false;
    }

    private void RebuildCollection()
    {
        foreach (var child in _collectionBox.GetChildren())
        {
            _collectionBox.RemoveChild(child);
            child.QueueFree();
        }

        var locale = _loaded.Project.PrimaryLocale;
        var endings = _progress.ListEndings(_loaded);
        AddCollectionTitle($"Kết thúc  ({endings.Count(e => e.Unlocked)}/{endings.Count})");
        foreach (var entry in endings)
        {
            // Giấu tên kết thúc chưa đạt, tên thường tiết lộ luôn truyện đi tới đâu.
            var label = new Label { Text = entry.Unlocked ? $"★  {entry.Ending.Name[locale] ?? entry.Ending.DisplayName}" : "☆  ???" };
            label.AddThemeColorOverride("font_color", entry.Unlocked ? Palette.Text : Palette.Text3);
            _collectionBox.AddChild(label);
        }

        var cgs = _progress.ListCgs(_loaded);
        AddCollectionTitle($"Gallery  ({cgs.Count(c => c.Unlocked)}/{cgs.Count})");
        if (cgs.Count == 0)
        {
            var empty = new Label { Text = "Chưa có ảnh nào — chọn ảnh CG cho node Kết thúc ở tab Cốt truyện." };
            empty.AddThemeColorOverride("font_color", Palette.Text3);
            _collectionBox.AddChild(empty);
            return;
        }

        var grid = new GridContainer { Columns = 4 };
        grid.AddThemeConstantOverride("h_separation", 10);
        grid.AddThemeConstantOverride("v_separation", 10);
        _collectionBox.AddChild(grid);
        foreach (var cg in cgs)
        {
            var texture = cg.Unlocked ? StageRenderer.LoadTexture(Path.Combine(_projectDir, cg.Src)) : null;
            var btn = new Button
            {
                Text = !cg.Unlocked ? "???" : texture is null ? "(thiếu file)" : "",
                Icon = texture,
                ExpandIcon = true,
                IconAlignment = HorizontalAlignment.Center,
                FocusMode = FocusModeEnum.None,
                Disabled = texture is null,
                CustomMinimumSize = new Vector2(200, 120),
            };
            btn.Pressed += () =>
            {
                _cgViewer.Texture = texture;
                _cgViewer.Visible = true;
            };
            grid.AddChild(btn);
        }
    }

    private void AddCollectionTitle(string text)
    {
        var title = new Label { Text = text };
        title.AddThemeColorOverride("font_color", Palette.NodeEnding);
        title.AddThemeFontSizeOverride("font_size", 22);
        _collectionBox.AddChild(title);
    }

    // ---------- biến / điều kiện ----------

    private VarValue GetVar(string name) => _vars.TryGetValue(name, out var v) ? v : VarValue.Of(0d);

    private bool Eval(Condition condition) => condition switch
    {
        CompareCondition c => Compare(GetVar(c.Variable), c.Op, c.Value),
        AndCondition a => a.Operands.All(Eval),
        OrCondition o => o.Operands.Any(Eval),
        NotCondition n => !Eval(n.Operand),
        _ => true,
    };

    private static bool Compare(VarValue a, ComparisonOp op, VarValue b) => op switch
    {
        ComparisonOp.Eq => a.Equals(b),
        ComparisonOp.Neq => !a.Equals(b),
        ComparisonOp.Gt => a.AsNumber() > b.AsNumber(),
        ComparisonOp.Gte => a.AsNumber() >= b.AsNumber(),
        ComparisonOp.Lt => a.AsNumber() < b.AsNumber(),
        ComparisonOp.Lte => a.AsNumber() <= b.AsNumber(),
        _ => false,
    };

    private void Apply(Effect effect)
    {
        var current = GetVar(effect.Variable);
        var value = effect.Value ?? VarValue.Of(0d);
        _vars[effect.Variable] = effect.Op switch
        {
            AssignOp.Set => value,
            AssignOp.Add => VarValue.Of(current.AsNumber() + value.AsNumber()),
            AssignOp.Sub => VarValue.Of(current.AsNumber() - value.AsNumber()),
            AssignOp.Mul => VarValue.Of(current.AsNumber() * value.AsNumber()),
            AssignOp.Div => value.AsNumber() != 0 ? VarValue.Of(current.AsNumber() / value.AsNumber()) : current,
            AssignOp.Toggle => VarValue.Of(!current.AsBoolean()),
            _ => current,
        };
    }

    // ---------- UI tĩnh ----------

    private void BuildTextBox()
    {
        _textBox = new PanelContainer { CustomMinimumSize = new Vector2(0, 120) };
        _textBox.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.04f, 0.05f, 0.09f, 0.85f),
            ContentMarginLeft = 18,
            ContentMarginRight = 18,
            ContentMarginTop = 12,
            ContentMarginBottom = 12,
        });
        _textBox.AnchorLeft = 0.03f;
        _textBox.AnchorRight = 0.97f;
        _textBox.AnchorTop = 0.72f;
        _textBox.AnchorBottom = 0.96f;

        var box = new VBoxContainer();
        _textBox.AddChild(box);

        _speakerLabel = new Label();
        _speakerLabel.AddThemeColorOverride("font_color", Palette.Accent2);
        box.AddChild(_speakerLabel);

        _textLabel = new RichTextLabel
        {
            BbcodeEnabled = false,
            FitContent = true,
            ScrollActive = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _textLabel.AddThemeColorOverride("default_color", Palette.Text);
        box.AddChild(_textLabel);

        _overlay.AddChild(_textBox);
    }

    private void BuildChoiceBox()
    {
        _choiceBox = new VBoxContainer { Visible = false };
        _choiceBox.AnchorLeft = 0.25f;
        _choiceBox.AnchorRight = 0.75f;
        _choiceBox.AnchorTop = 0.35f;
        _choiceBox.AnchorBottom = 0.9f;
        _choiceBox.AddThemeConstantOverride("separation", 8);
        _overlay.AddChild(_choiceBox);
    }

    private void BuildEndingPanel()
    {
        _endingPanel = new PanelContainer { Visible = false };
        _endingPanel.SetAnchorsPreset(LayoutPreset.FullRect);
        _endingPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(0.03f, 0.03f, 0.05f, 0.92f) });

        _endingCg = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            ClipContents = true,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _endingPanel.AddChild(_endingCg);

        var box = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        box.SetAnchorsPreset(LayoutPreset.FullRect);
        _endingPanel.AddChild(box);

        _endingLabel = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        _endingLabel.AddThemeColorOverride("font_color", Palette.NodeEnding);
        _endingLabel.AddThemeFontSizeOverride("font_size", 26);
        // Viền tối để tên kết thúc vẫn đọc được khi nằm đè lên ảnh CG sáng.
        _endingLabel.AddThemeColorOverride("font_outline_color", Palette.Bg);
        _endingLabel.AddThemeConstantOverride("outline_size", 10);
        box.AddChild(_endingLabel);

        var collectionBtn = new Button { Text = "Bộ sưu tập", SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        collectionBtn.Pressed += OpenCollection;
        box.AddChild(collectionBtn);

        var closeBtn = new Button { Text = "Đóng", SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        closeBtn.Pressed += () => _onClose();
        box.AddChild(closeBtn);

        _overlay.AddChild(_endingPanel);
    }

    private void BuildSlotPanel()
    {
        _slotPanel = new PanelContainer { Visible = false };
        _slotPanel.SetAnchorsPreset(LayoutPreset.FullRect);
        _slotPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.03f, 0.03f, 0.05f, 0.94f),
            ContentMarginLeft = 32,
            ContentMarginRight = 32,
            ContentMarginTop = 24,
            ContentMarginBottom = 24,
        });

        var box = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        box.AddThemeConstantOverride("separation", 14);
        _slotPanel.AddChild(box);

        _slotTitle = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        _slotTitle.AddThemeColorOverride("font_color", Palette.Text);
        _slotTitle.AddThemeFontSizeOverride("font_size", 22);
        box.AddChild(_slotTitle);

        _slotGrid = new GridContainer { Columns = 5 };
        _slotGrid.AddThemeConstantOverride("h_separation", 10);
        _slotGrid.AddThemeConstantOverride("v_separation", 10);
        box.AddChild(_slotGrid);

        var cancel = new Button { Text = "Huỷ  (Esc)", SizeFlagsHorizontal = SizeFlags.ShrinkCenter, FocusMode = FocusModeEnum.None };
        cancel.Pressed += CloseSlotPanel;
        box.AddChild(cancel);

        _overlay.AddChild(_slotPanel);
    }

    private void BuildCollectionPanel()
    {
        _collectionPanel = new PanelContainer { Visible = false };
        _collectionPanel.SetAnchorsPreset(LayoutPreset.FullRect);
        _collectionPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color(0.03f, 0.03f, 0.05f, 0.96f) });

        var margin = new MarginContainer();
        foreach (var side in new[] { "left", "right", "top", "bottom" }) margin.AddThemeConstantOverride($"margin_{side}", 28);
        _collectionPanel.AddChild(margin);

        var outer = new VBoxContainer();
        outer.AddThemeConstantOverride("separation", 12);
        margin.AddChild(outer);

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        outer.AddChild(scroll);
        _collectionBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _collectionBox.AddThemeConstantOverride("separation", 8);
        scroll.AddChild(_collectionBox);

        var close = new Button { Text = "Đóng  (Esc)", SizeFlagsHorizontal = SizeFlags.ShrinkCenter, FocusMode = FocusModeEnum.None };
        close.Pressed += CloseCollection;
        outer.AddChild(close);

        // Thêm sau cùng để PanelContainer vẽ ảnh phủ lên cả danh sách.
        _cgViewer = new TextureRect
        {
            Visible = false,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            ClipContents = true,
            MouseFilter = MouseFilterEnum.Stop,
        };
        _cgViewer.GuiInput += ev =>
        {
            if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) _cgViewer.Visible = false;
        };
        _collectionPanel.AddChild(_cgViewer);

        _overlay.AddChild(_collectionPanel);
    }
}
