namespace TurfTime2.Helpers;

/// <summary>
/// Implemented by pages reached from the bottom tab bar that contain expandable sections
/// (accordions). The shell calls <see cref="CollapseExpandersOnTabNavigation"/> whenever the
/// user switches to the page's tab so it always opens with every section minimised.
/// </summary>
public interface ICollapseOnTabNavigation
{
    void CollapseExpandersOnTabNavigation();
}
