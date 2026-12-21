using System.Collections.Generic;
using UnityEngine;

namespace ThermalCamera;

internal readonly struct ContactBox
{
    internal readonly Rect Area;
    internal readonly float Scale;
    internal readonly bool Selected, Datalink, Friendly;

    internal ContactBox(Rect area, float scale, bool selected, bool datalink, bool friendly) =>
        (Area, Scale, Selected, Datalink, Friendly) = (area, scale, selected, datalink, friendly);
}

internal sealed class Hud
{
    private static readonly Color Ink = new(1f, 1f, 1f, 0.96f);
    private static readonly Color FriendlyInk = new(0.35f, 0.66f, 1f, 0.96f);
    private static readonly Color UnknownInk = new(0.68f, 0.68f, 0.68f, 0.92f);
    private SpleenFont font;
    private int fontWidth, fontScale;
    private MfdMarks mesh;
    private Matrix4x4 transform;
    internal static readonly Vector2 PanelSize = new(1280f, 840f);
    internal SpleenFont PanelFont { get; } = new(8);

    internal void Draw(Texture feed, IReadOnlyList<ContactBox> highlights, float zoom, float yaw, float pitch, float distance, float far, string state, BombSight bombSight,
        (string Name, string Details) contact, string weapon, string flares, int targets, float altitude, float bank, float aircraftPitch, float? noseHeading, float modePulse, MfdMarks panel = null)
    {
        mesh = panel;
        transform = Matrix4x4.identity;
        var oldColor = Color.white;
        var oldDepth = 0;
        if (panel == null)
        {
            oldColor = GUI.color;
            oldDepth = GUI.depth;
            GUI.depth = -10000;
        }
        var w = panel == null ? (float)Screen.width : PanelSize.x;
        var h = panel == null ? (float)Screen.height : PanelSize.y;
        var s = Mathf.Clamp(h / 1080f, 0.65f, 1.65f);
        var x = w / 2;
        var y = h / 2;
        var pad = 33 * s;
        var glyphWidth = h >= 1400 && w >= 1600 ? 16 : h >= 1000 && w >= 1280 ? 12 : 8;
        fontScale = h >= 2000 && w >= 3000 ? 2 : 1;
        if (panel == null && fontWidth != glyphWidth)
        {
            font?.Dispose();
            font = new SpleenFont(glyphWidth);
            fontWidth = glyphWidth;
        }
        var textHeight = Mathf.Max(25f * s, 2f * glyphWidth * fontScale + 2f);

        if (panel == null)
        {
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(0, 0, w, h), feed, ScaleMode.StretchToFill, false);
        }
        foreach (var box in highlights)
            DrawHighlight(box, w, h, s);
        var readoutWidth = 280 * s;
        Label(new Rect(pad, pad, readoutWidth, textHeight), "THERMAL  /  WHITE HOT");
        Label(new Rect(pad, pad + textHeight, readoutWidth, textHeight), $"OPT {zoom:00.0}×     FAR {far / 1000f:0} KM");

        var readout = distance > 0 ? $"{distance / 1000f:0.00} KM" : "—";
        var right = w - pad - readoutWidth;
        if (modePulse > 0f)
        {
            DrawRect(right, pad, readoutWidth, textHeight, new Color(Ink.r, Ink.g, Ink.b, modePulse * 0.19f));
            DrawRect(right, pad + textHeight - 2f * s, readoutWidth, 2f * s,
                new Color(Ink.r, Ink.g, Ink.b, modePulse * Ink.a));
        }
        Label(new Rect(right, pad, readoutWidth, textHeight), state, TextAnchor.MiddleRight);
        Label(new Rect(right, pad + textHeight, readoutWidth, textHeight),
            $"EL {pitch:+00.0;-00.0;00.0}°    RNG {readout}", TextAnchor.MiddleRight);

        if (!string.IsNullOrEmpty(contact.Name))
        {
            Label(new Rect(pad, pad + textHeight * 2f, readoutWidth, textHeight), contact.Name);
            Label(new Rect(pad, pad + textHeight * 3f, readoutWidth, textHeight), contact.Details);
        }

        var unit = Mathf.Min(w / 1920f, h / 1050f);
        var stroke = Mathf.Max(1f, unit);
        var tapeX = x + 423f * unit;
        DrawHeading(x, y - 335f * unit, yaw, unit, stroke, textHeight);
        DrawTape(tapeX, y, aircraftPitch, 2.5f, unit, stroke, "PITCH");
        DrawTape(tapeX + 145f * unit, y, altitude, 100f, unit, stroke, "ALT M");
        DrawSight(x, y, unit, stroke);
        DrawBank(x, y + 330f * unit, bank, unit, stroke, textHeight);
        if (noseHeading is float relativeHeading)
            DrawNoseCompass(x, h - 72f * unit, relativeHeading, unit);

        var equipment = new Rect(x - 430f * unit, y - 1.5f * textHeight, 230f * unit, textHeight);
        Label(equipment, weapon);
        equipment.y += textHeight;
        Label(equipment, $"FLARES {flares}");
        equipment.y += textHeight;
        Label(equipment, $"TARGETS {targets}");

        if (bombSight.Enabled && bombSight.Marker is Vector2 marker)
            DrawBombMarker(new Vector2(marker.x * w, marker.y * h), s, bombSight.InBlastArea);

        var footer = new Rect(pad, h - pad - textHeight, w - pad * 2f, textHeight);
        if (bombSight.Enabled)
        {
            Label(new Rect(pad, footer.y - textHeight, footer.width, textHeight), bombSight.Readout);
            var fuse = bombSight.FuseReadout;
            if (!string.IsNullOrEmpty(fuse))
                Label(new Rect(pad, footer.y - 2f * textHeight, footer.width, textHeight), fuse);
        }
        if (panel == null)
        {
            GUI.color = oldColor;
            GUI.depth = oldDepth;
        }
        mesh = null;
    }

    private void DrawBombMarker(Vector2 centre, float scale, bool inBlastArea)
    {
        var previousMatrix = CurrentMatrix;
        Rotate(45f, centre);
        var gap = 8f * scale;
        var length = 17f * scale;
        var stroke = Mathf.Max(2f, 2.5f * scale);
        var color = inBlastArea ? new Color(0.9f, 0.06f, 0.04f) : Ink;
        DrawBombArm(centre.x - gap - length, centre.y - stroke * 0.5f, length, stroke, color);
        DrawBombArm(centre.x + gap, centre.y - stroke * 0.5f, length, stroke, color);
        DrawBombArm(centre.x - stroke * 0.5f, centre.y - gap - length, stroke, length, color);
        DrawBombArm(centre.x - stroke * 0.5f, centre.y + gap, stroke, length, color);
        CurrentMatrix = previousMatrix;
    }

    private void DrawBombArm(float x, float y, float width, float height, Color color)
    {
        DrawRect(x - 1f, y - 1f, width + 2f, height + 2f, new Color(1f, 1f, 1f, 0.7f));
        DrawRect(x, y, width, height, color);
    }

    private void DrawTape(float x, float y, float value, float step, float scale, float stroke, string title)
    {
        var row = 42f * scale;
        var width = 90f * scale;
        Label(new Rect(x - width, y - 167f * scale, width, row), title, TextAnchor.MiddleRight);
        var first = Mathf.FloorToInt(value / step);
        for (var i = first - 16; i <= first + 16; i++)
        {
            var offset = (i - value / step) * 9f * scale;
            if (Mathf.Abs(offset) > 136f * scale)
                continue;
            var major = i % 4 == 0;
            var length = (major ? 31f : 11f) * scale;
            DrawReticle(x - length, y - offset, length, stroke);
            if (major && Mathf.Abs(offset) > row * 0.62f)
                Label(new Rect(x - width, y - offset - row / 2f, width - 38f * scale, row),
                    $"{i * step:0}", TextAnchor.MiddleRight);
        }
        DrawReticle(x + 4f * scale, y, 12f * scale, stroke);
        Label(new Rect(x - width, y - row / 2f, width - 38f * scale, row),
            $"{value:0}", TextAnchor.MiddleRight);
    }

    private void DrawHeading(float x, float y, float heading, float scale, float stroke, float row)
    {
        var centre = Mathf.RoundToInt(heading / 5f);
        for (var i = centre - 5; i <= centre + 5; i++)
        {
            var offset = (i * 5f - heading) * 12f * scale;
            var major = i % 2 == 0;
            DrawReticle(x + offset, y, stroke, (major ? 21f : 11f) * scale);
            if (major)
                Label(new Rect(x + offset - 28f * scale, y - row, 56f * scale, row),
                    $"{Mathf.Repeat(i * 5f, 360f):000}", TextAnchor.MiddleCenter);
        }
        DrawReticle(x - 7f * scale, y + 25f * scale, 14f * scale, stroke);
    }

    private void DrawSight(float x, float y, float scale, float stroke)
    {
        for (var side = -1; side <= 1; side += 2)
        {
            var inner = side < 0 ? 250f : -138f;
            DrawReticle(x - inner * scale, y, 112f * scale, stroke);
            DrawReticle(x, y + (side < 0 ? -250f : 138f) * scale, stroke, 112f * scale);
            DrawReticle(x + (side < 0 ? -65f : 14f) * scale, y, 51f * scale, stroke);
            DrawReticle(x, y + (side < 0 ? -65f : 14f) * scale, stroke, 51f * scale);
        }
    }

    private void DrawBank(float x, float y, float bank, float scale, float stroke, float row)
    {
        var matrix = CurrentMatrix;
        Rotate(-bank, new Vector2(x, y));
        DrawReticle(x - 148f * scale, y, 118f * scale, stroke);
        DrawReticle(x + 30f * scale, y, 118f * scale, stroke);
        CurrentMatrix = matrix;
        DrawReticle(x - 14f * scale, y, 28f * scale, stroke);
        Label(new Rect(x - 70f * scale, y + 16f * scale, 140f * scale, row),
            $"{bank:+0;-0;0}°", TextAnchor.MiddleCenter);
    }

    private void DrawNoseCompass(float x, float y, float heading, float scale)
    {
        var atlas = mesh == null ? font : PanelFont;
        var radius = 37.5f * scale;
        DrawSymbol(new Rect(x - radius, y - radius, 2f * radius, 2f * radius), atlas.CompassUv);

        var matrix = CurrentMatrix;
        Rotate(heading, new Vector2(x, y));
        var needle = 21f * scale;
        DrawSymbol(new Rect(x - needle, y - needle, 2f * needle, 2f * needle), atlas.NeedleUv);
        CurrentMatrix = matrix;

        void DrawSymbol(Rect area, Rect uv)
        {
            if (mesh != null)
                mesh.Symbol(area, uv, Ink, transform);
            else
            {
                GUI.color = Ink;
                GUI.DrawTextureWithTexCoords(area, atlas.Texture, uv, true);
            }
        }
    }

    internal static Rect HighlightBox(Rect area, float width, float height, float boxScale)
    {
        var scale = Mathf.Clamp(height / 1080f, 0.65f, 1.65f);
        var padding = Mathf.Max(3f, 4f * scale);
        var minimum = Mathf.Max(20f, 27f * scale);
        var boxWidth = Mathf.Min(width, boxScale * Mathf.Max(minimum, area.width * width + 2f * padding));
        var boxHeight = Mathf.Min(height, boxScale * Mathf.Max(minimum, area.height * height + 2f * padding));
        var left = Mathf.Clamp(area.center.x * width - boxWidth * 0.5f, 0f, width - boxWidth);
        var top = Mathf.Clamp(area.center.y * height - boxHeight * 0.5f, 0f, height - boxHeight);
        return new Rect(left, top, boxWidth, boxHeight);
    }

    private void DrawHighlight(ContactBox box, float width, float height, float scale)
    {
        var bounds = HighlightBox(box.Area, width, height, box.Scale);
        var ink = !box.Datalink ? UnknownInk : box.Friendly ? FriendlyInk : Ink;
        var left = bounds.xMin;
        var top = bounds.yMin;
        var right = bounds.xMax;
        var bottom = bounds.yMax;
        var stroke = Mathf.Max(1.5f, 1.65f * scale);
        DrawOutline(left, top, right, bottom, stroke + 2f, new Color(0.045f, 0.045f, 0.045f, 0.65f));
        DrawOutline(left + 1f, top + 1f, right - 1f, bottom - 1f, stroke, ink);
        if (!box.Selected)
            return;
        var arm = Mathf.Min(bounds.width, bounds.height) * 0.32f;
        Corner(new Vector2(left + 1f, top + 1f), 45f, arm, stroke, ink);
        Corner(new Vector2(right - 1f, top + 1f), 135f, arm, stroke, ink);
        Corner(new Vector2(right - 1f, bottom - 1f), 225f, arm, stroke, ink);
        Corner(new Vector2(left + 1f, bottom - 1f), 315f, arm, stroke, ink);
    }

    private void Corner(Vector2 corner, float angle, float length, float stroke, Color ink)
    {
        var previous = CurrentMatrix;
        Rotate(angle, corner);
        DrawRect(corner.x, corner.y - stroke * 0.5f, length, stroke, ink);
        CurrentMatrix = previous;
    }

    private void DrawOutline(float left, float top, float right, float bottom, float stroke, Color color)
    {
        DrawRect(left, top, right - left, stroke, color);
        DrawRect(left, bottom - stroke, right - left, stroke, color);
        DrawRect(left, top + stroke, stroke, bottom - top - stroke * 2f, color);
        DrawRect(right - stroke, top + stroke, stroke, bottom - top - stroke * 2f, color);
    }
    private void DrawRect(float x, float y, float w, float h, Color color)
    {
        if (mesh != null)
        {
            mesh.Quad(new Rect(x, y, w, h), color, transform);
            return;
        }
        GUI.color = color;
        GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);
    }

    private void DrawReticle(float x, float y, float w, float h)
    {
        DrawRect(x - 1f, y - 1f, w + 2f, h + 2f, new Color(0.045f, 0.045f, 0.045f, 0.70f));
        DrawRect(x, y, w, h, Ink);
    }
    private void Label(Rect area, string value, TextAnchor alignment = TextAnchor.MiddleLeft) =>
        (mesh == null ? font : PanelFont).Draw(area, value, alignment, mesh == null ? fontScale : 1, mesh == null ? null : mesh.Glyph);


    private Matrix4x4 CurrentMatrix
    {
        get => mesh == null ? GUI.matrix : transform;
        set
        {
            if (mesh == null)
                GUI.matrix = value;
            else
                transform = value;
        }
    }

    private void Rotate(float angle, Vector2 pivot)
    {
        if (mesh == null)
            GUIUtility.RotateAroundPivot(angle, pivot);
        else
            transform = Matrix4x4.Translate(pivot) * Matrix4x4.Rotate(Quaternion.Euler(0f, 0f, angle)) *
                Matrix4x4.Translate(-pivot) * transform;
    }

    internal void Dispose()
    {
        font?.Dispose();
        PanelFont.Dispose();
    }
}
