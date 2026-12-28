using VisorTray.Core.Settings;

namespace VisorTray.Core.Visor;

public sealed class VisorStateMachine
{
    private VisorIdleMode _idleMode;
    private bool _isHovered;
    private bool _isTransientPeek;
    private bool _isPinnedExpanded;
    private bool _isHiddenForFullscreen;
    private bool _isManuallyHidden;

    public VisorVisualState CurrentState { get; private set; }
    public bool IsPinnedExpanded => _isPinnedExpanded;
    public bool IsTransientPeek => _isTransientPeek;
    public bool IsHiddenForFullscreen => _isHiddenForFullscreen;
    public bool IsManuallyHidden => _isManuallyHidden;

    public event EventHandler<VisorVisualState>? StateChanged;

    public VisorStateMachine(VisorIdleMode idleMode)
    {
        _idleMode = idleMode;
        CurrentState = ResolveState();
    }

    public void SetIdleMode(VisorIdleMode idleMode)
    {
        _idleMode = idleMode;
        UpdateState();
    }

    public void SetHovered(bool hovered)
    {
        if (_isHovered == hovered)
        {
            return;
        }

        _isHovered = hovered;
        UpdateState();
    }

    public void SetTransientPeek(bool active)
    {
        if (_isTransientPeek == active)
        {
            return;
        }

        _isTransientPeek = active;
        UpdateState();
    }

    public void PinExpanded()
    {
        _isManuallyHidden = false;
        _isTransientPeek = false;
        _isPinnedExpanded = true;
        UpdateState();
    }

    public void Collapse()
    {
        _isPinnedExpanded = false;
        _isHovered = false;
        _isTransientPeek = false;
        UpdateState();
    }

    public void TogglePinnedExpanded()
    {
        if (_isPinnedExpanded)
        {
            Collapse();
        }
        else
        {
            PinExpanded();
        }
    }

    public void SetManuallyHidden(bool hidden)
    {
        if (_isManuallyHidden == hidden)
        {
            return;
        }

        _isManuallyHidden = hidden;
        if (hidden)
        {
            _isPinnedExpanded = false;
            _isHovered = false;
            _isTransientPeek = false;
        }

        UpdateState();
    }

    public void SetFullscreenHidden(bool hidden)
    {
        if (_isHiddenForFullscreen == hidden)
        {
            return;
        }

        _isHiddenForFullscreen = hidden;
        if (hidden)
        {
            _isPinnedExpanded = false;
            _isHovered = false;
            _isTransientPeek = false;
        }

        UpdateState();
    }

    private void UpdateState()
    {
        VisorVisualState next = ResolveState();
        if (next == CurrentState)
        {
            return;
        }

        CurrentState = next;
        StateChanged?.Invoke(this, next);
    }

    private VisorVisualState ResolveState()
    {
        if (_isManuallyHidden || _isHiddenForFullscreen)
        {
            return VisorVisualState.Hidden;
        }

        if (_isPinnedExpanded)
        {
            return VisorVisualState.Expanded;
        }

        if (_isHovered || _isTransientPeek)
        {
            return VisorVisualState.Peek;
        }

        return _idleMode == VisorIdleMode.AutoHideEdgeStrip
            ? VisorVisualState.EdgeStrip
            : VisorVisualState.Compact;
    }
}
