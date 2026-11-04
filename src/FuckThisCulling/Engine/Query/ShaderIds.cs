using System.Linq;
using UnityEngine;

namespace FuckThisCulling.Engine;

/// <summary>
/// The compute-shader property ids of <c>Visibility.compute</c>, resolved once. Every dispatch policy and the pipeline bind through these; no other file
/// calls <see cref="Shader.PropertyToID(string)"/>. Shader scalars are global, not per kernel.
/// </summary>
internal static class ShaderIds
{
    #region Hi-Z build

    /// <summary>The <c>H0</c>..<c>H12</c> hierarchy level textures the query kernel samples.</summary>
    internal static readonly int[] HizIds = Enumerable.Range(0, 13).Select(i => Shader.PropertyToID("H" + i)).ToArray();

    /// <summary>The <c>Reversed</c> depth convention flag.</summary>
    internal static readonly int ReversedId = Shader.PropertyToID("Reversed");

    /// <summary>
    /// <c>SystemInfo.usesReversedZBuffer</c>, read once: the depth convention is fixed by the graphics device for the process lifetime. Initialized with the
    /// property ids on first access, which is main-thread engine code.
    /// </summary>
    internal static readonly bool ReversedZ = SystemInfo.usesReversedZBuffer;

    /// <summary>The <c>SourceToken</c> query serial echoed in the packet header.</summary>
    internal static readonly int SourceTokenId = Shader.PropertyToID("SourceToken");

    /// <summary>The <c>SourceSize</c> level source dimensions.</summary>
    internal static readonly int SourceSizeId = Shader.PropertyToID("SourceSize");

    /// <summary>The <c>DestinationSize</c> level destination dimensions.</summary>
    internal static readonly int DestinationSizeId = Shader.PropertyToID("DestinationSize");

    /// <summary>The <c>RecordSource</c> flag of the level-0 copy.</summary>
    internal static readonly int RecordSourceId = Shader.PropertyToID("RecordSource");

    /// <summary>The <c>DepthInfo</c> buffer the copy kernel writes the depth statistics to.</summary>
    internal static readonly int DepthInfoId = Shader.PropertyToID("DepthInfo");

    /// <summary>The <c>Source</c> level source texture.</summary>
    internal static readonly int SourceId = Shader.PropertyToID("Source");

    /// <summary>The <c>Destination</c> level destination texture.</summary>
    internal static readonly int DestinationId = Shader.PropertyToID("Destination");

    /// <summary>The <c>FullDepth</c> full-resolution depth texture.</summary>
    internal static readonly int FullDepthId = Shader.PropertyToID("FullDepth");

    #endregion

    #region Query dispatch

    /// <summary>The <c>FullSize</c> full-resolution dimensions.</summary>
    internal static readonly int FullSizeId = Shader.PropertyToID("FullSize");

    /// <summary>The <c>BoxCount</c> number of query boxes.</summary>
    internal static readonly int BoxCountId = Shader.PropertyToID("BoxCount");

    /// <summary>The <c>LevelCount</c> number of hierarchy levels.</summary>
    internal static readonly int LevelCountId = Shader.PropertyToID("LevelCount");

    /// <summary>The <c>TopOrigin</c> depth Y mapping flag.</summary>
    internal static readonly int TopOriginId = Shader.PropertyToID("TopOrigin");

    /// <summary>The <c>VP</c> query view-projection matrix.</summary>
    internal static readonly int VpId = Shader.PropertyToID("VP");

    /// <summary>The <c>CameraPosition</c> query origin.</summary>
    internal static readonly int CameraPositionId = Shader.PropertyToID("CameraPosition");

    /// <summary>The <c>NearPlane</c> camera near clip distance.</summary>
    internal static readonly int NearPlaneId = Shader.PropertyToID("NearPlane");

    /// <summary>The <c>DepthBias</c> setting.</summary>
    internal static readonly int DepthBiasId = Shader.PropertyToID("DepthBias");

    /// <summary>The <c>RasterVP</c> raster view-projection matrix.</summary>
    internal static readonly int RasterVpId = Shader.PropertyToID("RasterVP");

    /// <summary>The <c>DepthBiasMaxMetres</c> bias ceiling.</summary>
    internal static readonly int DepthBiasMaxMetresId = Shader.PropertyToID("DepthBiasMaxMetres");

    /// <summary>The <c>DepthProjection</c> depth projection terms.</summary>
    internal static readonly int DepthProjectionId = Shader.PropertyToID("DepthProjection");

    /// <summary>The <c>SmallCullDistance</c> setting.</summary>
    internal static readonly int SmallCullDistanceId = Shader.PropertyToID("SmallCullDistance");

    /// <summary>The <c>Boxes</c> query bounds buffer.</summary>
    internal static readonly int BoxesId = Shader.PropertyToID("Boxes");

    /// <summary>The <c>Compact</c> packed result buffer.</summary>
    internal static readonly int CompactId = Shader.PropertyToID("Compact");

    /// <summary>The <c>PackedWordCount</c> of the change-mask kernel.</summary>
    internal static readonly int PackedWordCountId = Shader.PropertyToID("PackedWordCount");

    /// <summary>The <c>DirtyMaskOffset</c> of the change-mask kernel.</summary>
    internal static readonly int DirtyMaskOffsetId = Shader.PropertyToID("DirtyMaskOffset");

    /// <summary>The <c>PreviousVisibility</c> buffer the change-mask kernel compares against.</summary>
    internal static readonly int PreviousVisibilityId = Shader.PropertyToID("PreviousVisibility");

    /// <summary>The <c>BoxAxes</c> oriented-box axes buffer.</summary>
    internal static readonly int BoxAxesId = Shader.PropertyToID("BoxAxes");

    /// <summary>The <c>OrientedBoxes</c> flag.</summary>
    internal static readonly int OrientedBoxesId = Shader.PropertyToID("OrientedBoxes");

    #endregion

    #region Detail policy

    /// <summary>The <c>DetailMode</c> policy selector.</summary>
    internal static readonly int DetailModeId = Shader.PropertyToID("DetailMode");

    /// <summary>The <c>DetailOutputSize</c> display pixel size.</summary>
    internal static readonly int DetailOutputSizeId = Shader.PropertyToID("DetailOutputSize");

    /// <summary>The <c>DetailMinDistance</c> setting.</summary>
    internal static readonly int DetailMinDistanceId = Shader.PropertyToID("DetailMinDistance");

    /// <summary>The <c>DetailMaxDiameter</c> setting.</summary>
    internal static readonly int DetailMaxDiameterId = Shader.PropertyToID("DetailMaxDiameter");

    /// <summary>The <c>DetailMaxVisibleArea</c> setting.</summary>
    internal static readonly int DetailMaxVisibleAreaId = Shader.PropertyToID("DetailMaxVisibleArea");

    /// <summary>The <c>DetailBoundsScale</c> setting.</summary>
    internal static readonly int DetailBoundsScaleId = Shader.PropertyToID("DetailBoundsScale");

    /// <summary>The <c>DetailBoundsPadding</c> setting.</summary>
    internal static readonly int DetailBoundsPaddingId = Shader.PropertyToID("DetailBoundsPadding");

    /// <summary>The <c>DetailStaticBoundsPadding</c> setting.</summary>
    internal static readonly int DetailStaticBoundsPaddingId = Shader.PropertyToID("DetailStaticBoundsPadding");

    #endregion

    #region Decal and near-zone policies

    /// <summary>The <c>DecalVisibleSharePercent</c> setting.</summary>
    internal static readonly int DecalVisibleSharePercentId = Shader.PropertyToID("DecalVisibleSharePercent");

    /// <summary>The <c>DecalMinimumDistanceMetres</c> setting.</summary>
    internal static readonly int DecalMinimumDistanceMetresId = Shader.PropertyToID("DecalMinimumDistanceMetres");

    /// <summary>The <c>NearZoneDistance</c> setting.</summary>
    internal static readonly int NearZoneDistanceId = Shader.PropertyToID("NearZoneDistance");

    /// <summary>The <c>NearZoneVP</c> zone view-projection matrix.</summary>
    internal static readonly int NearZoneVPId = Shader.PropertyToID("NearZoneVP");

    /// <summary>The <c>NearZoneBand</c> band limits.</summary>
    internal static readonly int NearZoneBandId = Shader.PropertyToID("NearZoneBand");

    #endregion

    #region Near-occluder ignore

    /// <summary>The <c>NearIgnoreEnabled</c> flag.</summary>
    internal static readonly int NearIgnoreEnabledId = Shader.PropertyToID("NearIgnoreEnabled");

    /// <summary>The <c>NearIgnoreRawDepth</c> raw depth limit.</summary>
    internal static readonly int NearIgnoreRawDepthId = Shader.PropertyToID("NearIgnoreRawDepth");

    /// <summary>The <c>NearIgnoreRangeRawDepth</c> raw depth a near-ignored sample reads as (the range cap).</summary>
    internal static readonly int NearIgnoreRangeRawDepthId = Shader.PropertyToID("NearIgnoreRangeRawDepth");

    /// <summary>The <c>NearIgnoreRect</c> source-pixel rectangle.</summary>
    internal static readonly int NearIgnoreRectId = Shader.PropertyToID("NearIgnoreRect");

    #endregion

    #region Actor mask

    /// <summary>The <c>IgnoreActors</c> flag.</summary>
    internal static readonly int IgnoreActorsId = Shader.PropertyToID("IgnoreActors");

    /// <summary>The <c>ActorMask</c> mask texture.</summary>
    internal static readonly int ActorMaskId = Shader.PropertyToID("ActorMask");

    /// <summary>The <c>ActorChain</c> flag of the actor-flagged pyramid.</summary>
    internal static readonly int ActorChainId = Shader.PropertyToID("ActorChain");

    #endregion

    #region Optic merge

    /// <summary>The <c>OpticMarginVP</c> margin view-projection matrix.</summary>
    internal static readonly int OpticMarginVpId = Shader.PropertyToID("OpticMarginVP");

    #endregion

    #region Held mask

    /// <summary>The <c>HeldMask</c> buffer.</summary>
    internal static readonly int HeldMaskId = Shader.PropertyToID("HeldMask");

    /// <summary>The <c>HeldMaskValid</c> flag.</summary>
    internal static readonly int HeldMaskValidId = Shader.PropertyToID("HeldMaskValid");

    /// <summary>The <c>HeldGlimpseMaxArea</c> setting.</summary>
    internal static readonly int HeldGlimpseMaxAreaId = Shader.PropertyToID("HeldGlimpseMaxArea");

    #endregion

    #region Off-screen behind hides

    /// <summary>The <c>BehindEnabled</c> flag.</summary>
    internal static readonly int BehindEnabledId = Shader.PropertyToID("BehindEnabled");

    /// <summary>The <c>BehindCone</c> cone vector.</summary>
    internal static readonly int BehindConeId = Shader.PropertyToID("BehindCone");

    /// <summary>The <c>BehindParams</c> scale and minimum.</summary>
    internal static readonly int BehindParamsId = Shader.PropertyToID("BehindParams");

    #endregion
}
