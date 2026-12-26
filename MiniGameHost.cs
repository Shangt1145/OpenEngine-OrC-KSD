using OpenEngine.Gpu;
using OpenEngine.Input;
using OpenEngine.Render;
using OpenEngine.Windows;
using Orc.Orcx;

/// <summary>
/// 客户端同进程小游戏宿主：把 orcx 小游戏会话挂到当前 GameWindow3D 上。
/// 不新开进程/窗口；小游戏运行时暂停牌局输入与推进，结束后恢复。
/// </summary>
internal sealed class MiniGameHost : IOrcxMiniGameHost, IDisposable
{
    private readonly GameWindow3D _window;
    private readonly object _gate = new();
    private OrcxMiniGameSession? _session;
    private TaskCompletionSource<OrcxMiniGameResult>? _tcs;
    private CancellationTokenRegistration _ctRegistration;
    private volatile bool _active;
    private InputFrame _input = InputFrame.Empty;
    private double _dt = 1.0 / 60.0;

    public MiniGameHost(GameWindow3D window)
    {
        _window = window;
    }

    public bool Active => _active;

    public void Dispose()
    {
        if (_active) { Complete(new OrcxMiniGameResult(1, "disposed")); }
    }

    public Task<OrcxMiniGameResult> RunAsync(OrcxMiniGameSession session, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<OrcxMiniGameResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_active)
            {
                tcs.SetException(new InvalidOperationException("已有小游戏正在运行。"));
                return tcs.Task;
            }

            _session = session;
            _tcs = tcs;
            _active = true;
            _input = InputFrame.Empty;
            _dt = 1.0 / 60.0;
        }

        void Activate()
        {
            _window.ReleaseMouse();
            _window.MouseLook = true;
            _window.Focus();
        }

        try
        {
            if (_window.IsHandleCreated) _window.BeginInvoke(Activate);
            else Activate();
        }
        catch
        {
            Complete(new OrcxMiniGameResult(1, "window-unavailable"));
            return tcs.Task;
        }

        if (ct.CanBeCanceled)
        {
            _ctRegistration = ct.Register(() => Complete(new OrcxMiniGameResult(1, "cancelled")));
        }

        return tcs.Task;
    }

    /// <summary>OnFrame 阶段调用：必须在 engine.Tick 轮询输入之前消费输入帧。</summary>
    public void CaptureInput(double dt)
    {
        if (!_active) { return; }
        _dt = dt;
        _input = _window.InputBackend.Poll();
        foreach (var key in _input.Pressed)
        {
            if (string.Equals(key, "Escape", StringComparison.OrdinalIgnoreCase))
            {
                Complete(new OrcxMiniGameResult(1, "escape"));
                return;
            }
        }
    }

    /// <summary>SpriteDraw 阶段调用：用当前帧的 SpritePass 作为 orcx 小游戏绘制表面并推进一帧。</summary>
    public void Render(SpritePass sprites)
    {
        if (!_active) { return; }
        OrcxMiniGameSession? session;
        lock (_gate) { session = _session; }
        if (session is null) { return; }

        var surface = new MiniGameSpriteSurface(sprites, _input);
        session.BindSurface(surface);
        session.Tick(_dt);
        if (session.Finished)
        {
            Complete(new OrcxMiniGameResult(session.WinnerSeat, session.FinishReason));
        }
    }

    private void Complete(OrcxMiniGameResult result)
    {
        TaskCompletionSource<OrcxMiniGameResult>? tcs;
        CancellationTokenRegistration registration;
        lock (_gate)
        {
            if (!_active) { return; }
            _active = false;
            _session = null;
            tcs = _tcs;
            _tcs = null;
            registration = _ctRegistration;
            _ctRegistration = default;
        }

        registration.Dispose();
        try
        {
            if (!_window.IsDisposed)
            {
                if (_window.IsHandleCreated) _window.BeginInvoke(() => _window.ReleaseMouse());
                else _window.ReleaseMouse();
            }
        }
        catch
        {
            // 窗口正在关闭，忽略恢复鼠标失败
        }

        tcs?.TrySetResult(result);
    }

    private sealed class MiniGameSpriteSurface : IOrcxMiniGameSurface
    {
        private readonly SpritePass _sprites;
        private readonly InputFrame _input;

        public MiniGameSpriteSurface(SpritePass sprites, InputFrame input)
        {
            _sprites = sprites;
            _input = input;
        }

        public int Width => _sprites.Width;
        public int Height => _sprites.Height;

        public bool IsKeyDown(string key)
            => _input.Pressed.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));

        public bool IsMouseDown(string button)
            => _input.Pressed.Any(k => string.Equals(k, button, StringComparison.OrdinalIgnoreCase));

        public double MouseDeltaX
            => _input.Axes.TryGetValue("mouse_x", out var value) ? value : 0;

        public double MouseDeltaY
            => _input.Axes.TryGetValue("mouse_y", out var value) ? value : 0;

        public void DrawRect(float x, float y, float width, float height, int argb, float angleDegrees = 0f)
        {
            if (width <= 0f || height <= 0f) { return; }
            _sprites.Draw(null, x + width * 0.5f, y + height * 0.5f, width, height,
                angleDegrees * MathF.PI / 180f, ToRgba(argb));
        }

        public void DrawLine(float x1, float y1, float x2, float y2, float thickness, int argb)
        {
            var dx = x2 - x1;
            var dy = y2 - y1;
            var length = MathF.Sqrt(dx * dx + dy * dy);
            if (length <= 0.001f) { return; }
            var angle = MathF.Atan2(dy, dx);
            _sprites.Draw(null, (x1 + x2) * 0.5f, (y1 + y2) * 0.5f, length,
                MathF.Max(1f, thickness), angle, ToRgba(argb));
        }

        private static Rgba ToRgba(int argb)
            => new((byte)((argb >> 16) & 0xFF), (byte)((argb >> 8) & 0xFF), (byte)(argb & 0xFF),
                (byte)((argb >> 24) & 0xFF));
    }
}
