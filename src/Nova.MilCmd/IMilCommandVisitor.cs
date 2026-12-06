using JetBrains.Annotations;
using Nova.Geometry;

namespace Nova.MilCmd;

[PublicAPI]
public interface IMilCommandVisitor
{
    public void VisitUnknown(MilCommandKind kind, ReadOnlySpan<byte> payload);

    public void VisitChannelCreateResource(ResourceHandle handle, MilResourceType type);

    public void VisitChannelDeleteResource(ResourceHandle handle);

    public void VisitTransportSyncFlush();

    public void VisitVisualCreate(ResourceHandle handle);

    public void VisitVisualSetOffset(ResourceHandle handle, double offsetX, double offsetY);

    public void VisitVisualSetTransform(ResourceHandle handle, ResourceHandle transform);

    public void VisitVisualSetClip(ResourceHandle handle, ResourceHandle clip);

    public void VisitVisualSetAlpha(ResourceHandle handle, double alpha);

    public void VisitVisualSetContent(ResourceHandle handle, ResourceHandle content);

    public void VisitVisualSetEffect(ResourceHandle handle, ResourceHandle effect);

    public void VisitVisualSetAlphaMask(ResourceHandle handle, ResourceHandle opacityMask);

    public void VisitVisualRemoveAllChildren(ResourceHandle handle);

    public void VisitVisualRemoveChild(ResourceHandle handle, ResourceHandle child);

    public void VisitVisualInsertChildAt(ResourceHandle handle, ResourceHandle child, uint index);

    public void VisitTargetSetRoot(ResourceHandle handle, ResourceHandle root);

    public void VisitTargetSetClearColor(ResourceHandle handle, ColorRgba color);

    public void VisitTargetInvalidate(ResourceHandle handle, Rect dirty);

    public void VisitRenderData(ResourceHandle handle, ReadOnlySpan<byte> renderData);

    public void VisitSolidColorBrush(ResourceHandle handle, double opacity, ColorRgba color, ResourceHandle transform);

    public void VisitLinearGradientBrush(
        ResourceHandle handle,
        double opacity,
        Point startPoint,
        Point endPoint,
        BrushMappingMode mappingMode,
        GradientSpreadMethod spreadMethod,
        ReadOnlySpan<GradientStop> stops,
        ResourceHandle transform,
        ResourceHandle relativeTransform);

    public void VisitRadialGradientBrush(
        ResourceHandle handle,
        double opacity,
        Point center,
        double radiusX,
        double radiusY,
        Point gradientOrigin,
        BrushMappingMode mappingMode,
        GradientSpreadMethod spreadMethod,
        ReadOnlySpan<GradientStop> stops,
        ResourceHandle transform,
        ResourceHandle relativeTransform);

    public void VisitVisualBrush(
        ResourceHandle handle,
        double opacity,
        Rect viewport,
        Rect viewbox,
        BrushMappingMode viewportUnits,
        BrushMappingMode viewboxUnits,
        Stretch stretch,
        TileMode tileMode,
        ResourceHandle visual,
        ResourceHandle transform);

    public void VisitVisualBrush(
        ResourceHandle handle,
        double opacity,
        Rect viewport,
        Rect viewbox,
        BrushMappingMode viewportUnits,
        BrushMappingMode viewboxUnits,
        Stretch stretch,
        TileMode tileMode,
        ResourceHandle visual,
        ResourceHandle transform,
        ResourceHandle relativeTransform)
    {
        _ = relativeTransform;
        VisitVisualBrush(handle, opacity, viewport, viewbox, viewportUnits, viewboxUnits, stretch, tileMode, visual, transform);
    }

    public void VisitDropShadowEffect(
        ResourceHandle handle,
        double shadowDepth,
        ColorRgba color,
        double direction,
        double opacity,
        double blurRadius,
        int renderingBias);

    public void VisitBlurEffect(
        ResourceHandle handle,
        double radius,
        int kernelType,
        int renderingBias);
    public void VisitImageBrush(
        ResourceHandle handle,
        double opacity,
        Rect viewport,
        Rect viewbox,
        BrushMappingMode viewportUnits,
        BrushMappingMode viewboxUnits,
        Stretch stretch,
        TileMode tileMode,
        ResourceHandle imageSource,
        ResourceHandle transform);

    public void VisitImageBrush(
        ResourceHandle handle,
        double opacity,
        Rect viewport,
        Rect viewbox,
        BrushMappingMode viewportUnits,
        BrushMappingMode viewboxUnits,
        Stretch stretch,
        TileMode tileMode,
        ResourceHandle imageSource,
        ResourceHandle transform,
        ResourceHandle relativeTransform)
    {
        _ = relativeTransform;
        VisitImageBrush(handle, opacity, viewport, viewbox, viewportUnits, viewboxUnits, stretch, tileMode, imageSource, transform);
    }

    public void VisitTranslateTransform(ResourceHandle handle, double x, double y);

    public void VisitScaleTransform(ResourceHandle handle, double scaleX, double scaleY, double centerX, double centerY);

    public void VisitRotateTransform(ResourceHandle handle, double angle, double centerX, double centerY);

    public void VisitMatrixTransform(ResourceHandle handle, Matrix3x2 matrix);

    public void VisitTransformGroup(ResourceHandle handle, ReadOnlySpan<ResourceHandle> children);

    public void VisitSkewTransform(ResourceHandle handle, double angleX, double angleY, double centerX, double centerY)
    {
        _ = handle;
        _ = angleX;
        _ = angleY;
        _ = centerX;
        _ = centerY;
    }

    public void VisitGeometryGroup(ResourceHandle handle, ResourceHandle transform, uint fillRule, ReadOnlySpan<ResourceHandle> children)
    {
        _ = handle;
        _ = transform;
        _ = fillRule;
        _ = children;
    }

    public void VisitCombinedGeometry(ResourceHandle handle, ResourceHandle transform, uint combineMode, ResourceHandle geometry1, ResourceHandle geometry2)
    {
        _ = handle;
        _ = transform;
        _ = combineMode;
        _ = geometry1;
        _ = geometry2;
    }

    public void VisitGeometryDrawing(ResourceHandle handle, ResourceHandle brush, ResourceHandle pen, ResourceHandle geometry)
    {
        _ = handle;
        _ = brush;
        _ = pen;
        _ = geometry;
    }

    public void VisitGlyphRunDrawing(ResourceHandle handle, ResourceHandle glyphRun, ResourceHandle foregroundBrush)
    {
        _ = handle;
        _ = glyphRun;
        _ = foregroundBrush;
    }

    public void VisitImageDrawing(ResourceHandle handle, Rect rect, ResourceHandle imageSource)
    {
        _ = handle;
        _ = rect;
        _ = imageSource;
    }

    public void VisitDrawingGroup(
        ResourceHandle handle,
        double opacity,
        ResourceHandle clipGeometry,
        ResourceHandle opacityMask,
        ResourceHandle transform,
        ReadOnlySpan<ResourceHandle> children)
    {
        _ = handle;
        _ = opacity;
        _ = clipGeometry;
        _ = opacityMask;
        _ = transform;
        _ = children;
    }

    public void VisitDrawingImage(ResourceHandle handle, ResourceHandle drawing)
    {
        _ = handle;
        _ = drawing;
    }

    public void VisitDrawingBrush(
        ResourceHandle handle,
        double opacity,
        Rect viewport,
        Rect viewbox,
        BrushMappingMode viewportUnits,
        BrushMappingMode viewboxUnits,
        Stretch stretch,
        TileMode tileMode,
        ResourceHandle drawing,
        ResourceHandle transform,
        ResourceHandle relativeTransform)
    {
        _ = handle;
        _ = opacity;
        _ = viewport;
        _ = viewbox;
        _ = viewportUnits;
        _ = viewboxUnits;
        _ = stretch;
        _ = tileMode;
        _ = drawing;
        _ = transform;
        _ = relativeTransform;
    }

    public void VisitPathGeometry(ResourceHandle handle, ResourceHandle transform, ReadOnlySpan<byte> pathData);

    public void VisitPathGeometry(ResourceHandle handle, ResourceHandle transform, uint fillRule, ReadOnlySpan<byte> pathData)
    {
        _ = fillRule;
        VisitPathGeometry(handle, transform, pathData);
    }

    public void VisitRectangleGeometry(ResourceHandle handle, Rect rectangle, double radiusX, double radiusY, ResourceHandle transform);

    public void VisitLineGeometry(ResourceHandle handle, Point start, Point endPoint, ResourceHandle transform);

    public void VisitEllipseGeometry(ResourceHandle handle, Point center, double radiusX, double radiusY, ResourceHandle transform);

    public void VisitPen(ResourceHandle handle, ResourceHandle brush, double thickness, double miterLimit);

    public void VisitPen(
        ResourceHandle handle,
        ResourceHandle brush,
        double thickness,
        double miterLimit,
        uint startLineCap,
        uint endLineCap,
        uint dashCap,
        uint lineJoin,
        ResourceHandle dashStyle)
    {
        _ = startLineCap;
        _ = endLineCap;
        _ = dashCap;
        _ = lineJoin;
        _ = dashStyle;
        VisitPen(handle, brush, thickness, miterLimit);
    }

    public void VisitDashStyle(ResourceHandle handle, double offset, ReadOnlySpan<double> dashes)
    {
        _ = handle;
        _ = offset;
        _ = dashes;
    }

    public void VisitGlyphRunCreate(
        ResourceHandle handle,
        FontFaceToken font,
        Point origin,
        float emSize,
        ReadOnlySpan<ushort> glyphs,
        ReadOnlySpan<float> advances);

    public void VisitGlyphRunCreate(
        ResourceHandle handle,
        FontFaceToken font,
        Point origin,
        float emSize,
        ReadOnlySpan<ushort> glyphs,
        ReadOnlySpan<float> advances,
        ReadOnlySpan<float> offsets)
    {
        _ = offsets;
        VisitGlyphRunCreate(handle, font, origin, emSize, glyphs, advances);
    }

    public void VisitDrawLine(Point start, Point endPoint, ResourceHandle pen);

    public void VisitDrawRectangle(Rect rectangle, ResourceHandle brush, ResourceHandle pen);

    public void VisitDrawRoundedRectangle(Rect rectangle, double radiusX, double radiusY, ResourceHandle brush, ResourceHandle pen);

    public void VisitDrawEllipse(Point center, double radiusX, double radiusY, ResourceHandle brush, ResourceHandle pen);

    public void VisitDrawGeometry(ResourceHandle brush, ResourceHandle pen, ResourceHandle geometry);

    public void VisitDrawGlyphRun(ResourceHandle foreground, ResourceHandle glyphRun);

    public void VisitDrawImage(Rect rectangle, ResourceHandle imageSource);

    public void VisitDrawDrawing(ResourceHandle drawing);

    public void VisitPushClip(ResourceHandle clip);

    public void VisitPushOpacityMask(ResourceHandle opacityMask);

    /// <summary>
    /// A balanced PushOpacityMask/Pop pair collapsed by the parser: the render-data bytes
    /// between the two (inclusive of neither op) plus the stream's dependents. The parser
    /// delivers this instead of the inline ops so the slave can render the range offscreen
    /// and composite it with the mask brush. Nested masked ranges are delivered as nested
    /// calls; the mask stack is implicit.
    /// </summary>
    public void VisitMaskedRange(ResourceHandle mask, ReadOnlyMemory<byte> renderData, ReadOnlyMemory<ResourceHandle> dependents);

    public void VisitPushOpacity(double opacity);

    public void VisitPushTransform(ResourceHandle transform);

    public void VisitPushGuidelineSet(ResourceHandle guidelines);

    public void VisitPushGuidelineY1(double coordinate);

    public void VisitPushGuidelineY2(double leadingCoordinate, double offsetToDrivenCoordinate);

    public void VisitPushEffect();

    public void VisitPop();
}
