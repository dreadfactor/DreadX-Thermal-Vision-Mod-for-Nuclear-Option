using System.Collections.Generic;
using UnityEngine;

namespace ThermalCamera;

internal sealed class ContactLock
{
    internal Unit Target { get; private set; }
    internal GlobalPosition? Point { get; private set; }
    internal bool Visible { get; private set; }
    private string name;
    private Vector3 motion;
    private bool hasMotion, receivingDatalink;
    internal string State => Visible ? "TRACK" : receivingDatalink ? "DATALINK" : "HOLD";

    internal void Acquire(Unit target, GlobalPosition point, FactionHQ hq)
    {
        Clear();
        Target = target;
        Point = point;
        Describe(target, hq, out name, out _, out _);
    }

    internal void Clear()
    {
        Target = null;
        Point = null;
        Visible = false;
        name = "";
        motion = Vector3.zero;
        hasMotion = receivingDatalink = false;
    }

    internal void Update(IReadOnlyList<(Unit Unit, Rect Area, float Scale)> contacts, FactionHQ hq, bool followDatalink)
    {
        Visible = false;
        hasMotion = receivingDatalink = false;
        if (!Target || Target.disabled)
            return;
        foreach (var contact in contacts)
        {
            if (contact.Unit != Target)
                continue;
            Visible = true;
            Point = Position(Target).ToGlobalPosition();
            Describe(Target, hq, out name, out motion, out hasMotion);
            return;
        }
        if (followDatalink && hq && hq.IsTargetBeingTracked(Target) && hq.TryGetKnownPosition(Target, out var point))
        {
            Point = point;
            receivingDatalink = true;
        }
    }

    internal static Vector3 Position(Unit unit)
    {
        var offset = unit.definition ? Mathf.Min(unit.definition.height * 0.25f, 10f) : 0f;
        return unit.transform.position + Vector3.up * offset;
    }

    internal static Unit CentreContact(IReadOnlyList<(Unit Unit, Rect Area, float Scale)> contacts, Camera sensor, float width, float height)
    {
        var centre = new Vector2(width * 0.5f, height * 0.5f);
        var best = float.PositiveInfinity;
        Unit target = null;
        foreach (var (unit, area, boxScale) in contacts)
        {
            if (!unit || unit.disabled || !Hud.HighlightBox(area, width, height, boxScale).Contains(centre))
                continue;
            var projected = sensor.WorldToViewportPoint(Position(unit));
            if (projected.z <= 0f)
                continue;
            var displacement = new Vector2((projected.x - 0.5f) * width, (projected.y - 0.5f) * height);
            var score = displacement.sqrMagnitude + projected.z * 0.002f;
            if (score < best)
            {
                best = score;
                target = unit;
            }
        }
        return target;
    }

    internal (string Name, string Details) Readout(Unit centred, Vector3 observer, FactionHQ hq)
    {
        if (Point.HasValue)
            return (name, Details(Point.Value.ToLocalPosition(), observer, motion, hasMotion, State));
        if (!centred)
            return default;
        Describe(centred, hq, out var label, out var velocity, out var speedKnown);
        return (label, Details(Position(centred), observer, velocity, speedKnown, "CONTACT"));
    }

    private static void Describe(Unit unit, FactionHQ hq, out string label, out Vector3 motion, out bool hasMotion)
    {
        var friendly = hq && unit.NetworkHQ == hq;
        var info = hq ? hq.GetTrackingData(unit.persistentID) : null;
        var identified = friendly || info != null;
        label = identified && !string.IsNullOrWhiteSpace(unit.unitName) ? unit.unitName : "UNIDENTIFIED CONTACT";
        hasMotion = unit.rb && (friendly || (info?.Observed() ?? false));
#if UNITY_6000_0_OR_NEWER
        motion = hasMotion ? unit.rb.linearVelocity : Vector3.zero;
#else
        motion = hasMotion ? unit.rb.velocity : Vector3.zero;
#endif
    }

    private static string Details(Vector3 position, Vector3 observer, Vector3 velocity, bool speedKnown, string state)
    {
        var range = Vector3.Distance(position, observer) / 1000f;
        if (!speedKnown)
            return $"{state}  {range:0.00} KM";
        var speed = velocity.magnitude * 3.6f;
        var course = new Vector2(velocity.x, velocity.z);
        return course.sqrMagnitude > 0.25f
            ? $"{state}  {range:0.00} KM  {speed:0} KM/H  {Mathf.Repeat(Mathf.Atan2(course.x, course.y) * Mathf.Rad2Deg, 360f):000}°"
            : $"{state}  {range:0.00} KM  {speed:0} KM/H";
    }
}
