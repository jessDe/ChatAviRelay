namespace ChatAvi;

internal enum SliderSignal { Visible, Drag, Project, Accurate, Radius, AvatarChanged, Mount, Size, HideLocal, ReceiverReset, Row }

internal sealed class ThemeSlider
{
    public bool Visible { get; private set; }
    public bool Accurate { get; private set; }
    public bool Project { get; private set; }
    public const int DefaultRadius = 5, MaxRadius = 50;
    public int Radius { get; private set; } = DefaultRadius;
    public bool AnyActive => Visible || Project;
    private bool _visibilityKnown;
    private ChatTheme? _pending;

    public void CancelDrag() => _pending = null;

    // Only the owner commits the last highlighted stop, once, on release.
    // Reformatting on every step would move the rail's origin mid-grab.
    public ChatTheme? Receive(SliderSignal signal, int value, ChatTheme current)
    {
        if (signal == SliderSignal.Radius)
        {
            Radius = Math.Clamp(value, 1, MaxRadius);
            return null;
        }
        if (signal == SliderSignal.Project)
        {
            Project = value == 1;
            return null;
        }
        if (signal == SliderSignal.Accurate)
        {
            Accurate = value == 1;
            return null;
        }
        if (signal == SliderSignal.AvatarChanged)
        {
            Accurate = false;
            Project = false;
            Radius = DefaultRadius;
            _visibilityKnown = false;
            Visible = false;
            CancelDrag();
            return null;
        }
        if (signal == SliderSignal.Visible)
        {
            _visibilityKnown = true;
            bool visible = value == 1;
            if (Visible != visible) CancelDrag();
            Visible = visible;
            return null;
        }
        if (signal != SliderSignal.Drag || value is < 0 or > 11) return null;
        // OSC only reports changes. A relay opened after the rail was enabled can
        // receive a grab without ever seeing the toggle. An explicit off still wins.
        if (!_visibilityKnown && value != 0) Visible = true;
        if (!Visible) return null;
        if (value == 0)
        {
            var next = _pending;
            CancelDrag();
            return next;
        }
        int start = PublicThemes.IndexOf(current);
        _pending = PublicThemes.At(Math.Clamp(start + value - 6, 0, PublicThemes.Labels.Length - 1));
        return null;
    }
}
