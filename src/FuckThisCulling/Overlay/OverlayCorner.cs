namespace FuckThisCulling.Overlay;

/// <summary>Screen corner the overlay panel is anchored to (<c>General/OverlayCorner</c>); placement keeps a fixed margin from the screen edges.</summary>
public enum OverlayCorner
{
    /// <summary>Anchored to the top-left screen corner.</summary>
    TopLeft,

    /// <summary>Anchored to the top-right screen corner.</summary>
    TopRight,

    /// <summary>Anchored to the bottom-left screen corner (the default).</summary>
    BottomLeft,

    /// <summary>Anchored to the bottom-right screen corner.</summary>
    BottomRight,
}
