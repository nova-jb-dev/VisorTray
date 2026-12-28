using VisorTray.Core.Physics;

namespace VisorTray.Core.Visor;

public sealed class VisorSpringEngine
{
    private readonly SpringDamper _width;
    private readonly SpringDamper _height;
    private readonly SpringDamper _topOffset;
    private readonly SpringDamper _cornerTop;
    private readonly SpringDamper _cornerBottom;
    private readonly SpringDamper _opacity;
    private readonly SpringDamper _expandedContentOpacity;

    public VisorSpringEngine(VisorTargetMetrics initial)
    {
        var geometrySpring = new SpringParameters(Stiffness: 380.0, Damping: 31.0, PositionTolerance: 0.1, VelocityTolerance: 0.1);
        var radiusSpring = new SpringParameters(Stiffness: 340.0, Damping: 30.0, PositionTolerance: 0.05, VelocityTolerance: 0.05);
        var fadeSpring = new SpringParameters(Stiffness: 280.0, Damping: 28.0, PositionTolerance: 0.005, VelocityTolerance: 0.005);

        _width = new SpringDamper(initial.Width, geometrySpring);
        _height = new SpringDamper(initial.Height, geometrySpring);
        _topOffset = new SpringDamper(initial.TopOffset, geometrySpring);
        _cornerTop = new SpringDamper(initial.CornerRadiusTop, radiusSpring);
        _cornerBottom = new SpringDamper(initial.CornerRadiusBottom, radiusSpring);
        _opacity = new SpringDamper(initial.Opacity, fadeSpring);
        _expandedContentOpacity = new SpringDamper(initial.ExpandedContentOpacity, fadeSpring);
    }

    public bool IsSettled =>
        _width.IsSettled &&
        _height.IsSettled &&
        _topOffset.IsSettled &&
        _cornerTop.IsSettled &&
        _cornerBottom.IsSettled &&
        _opacity.IsSettled &&
        _expandedContentOpacity.IsSettled;

    public VisorFrameState CurrentFrame => BuildFrame();

    public void SetTarget(VisorTargetMetrics target, bool snapImmediately = false)
    {
        if (snapImmediately)
        {
            _width.SnapTo(target.Width);
            _height.SnapTo(target.Height);
            _topOffset.SnapTo(target.TopOffset);
            _cornerTop.SnapTo(target.CornerRadiusTop);
            _cornerBottom.SnapTo(target.CornerRadiusBottom);
            _opacity.SnapTo(target.Opacity);
            _expandedContentOpacity.SnapTo(target.ExpandedContentOpacity);
            return;
        }

        _width.Target = target.Width;
        _height.Target = target.Height;
        _topOffset.Target = target.TopOffset;
        _cornerTop.Target = target.CornerRadiusTop;
        _cornerBottom.Target = target.CornerRadiusBottom;
        _opacity.Target = target.Opacity;
        _expandedContentOpacity.Target = target.ExpandedContentOpacity;
    }

    public VisorFrameState Step(double deltaSeconds, bool reduceMotion = false)
    {
        _width.Step(deltaSeconds, reduceMotion);
        _height.Step(deltaSeconds, reduceMotion);
        _topOffset.Step(deltaSeconds, reduceMotion);
        _cornerTop.Step(deltaSeconds, reduceMotion);
        _cornerBottom.Step(deltaSeconds, reduceMotion);
        _opacity.Step(deltaSeconds, reduceMotion);
        _expandedContentOpacity.Step(deltaSeconds, reduceMotion);
        return BuildFrame();
    }

    private VisorFrameState BuildFrame()
    {
        double w = Math.Max(0.0, _width.Position);
        double h = Math.Max(0.0, _height.Position);
        double top = Math.Max(0.0, _topOffset.Position);
        double cTop = Math.Clamp(_cornerTop.Position, 0.0, Math.Min(w, h) / 2.0 + 0.5);
        double cBottom = Math.Clamp(_cornerBottom.Position, 0.0, Math.Min(w, h) / 2.0 + 0.5);
        double opacity = Math.Clamp(_opacity.Position, 0.0, 1.0);
        double expandedOpacity = Math.Clamp(_expandedContentOpacity.Position, 0.0, 1.0);
        VisorRect rect = VisorLayoutCalculator.ComputeInteractiveRect(w, h, top, opacity);

        return new VisorFrameState(w, h, top, cTop, cBottom, opacity, expandedOpacity, rect);
    }
}
