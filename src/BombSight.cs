using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ThermalCamera;

internal sealed class BombSight : IDisposable
{
    private enum Mode { Impact, Glide, Airburst, AutoFuse }

    private static readonly FieldInfo Prefab = AccessTools.Field(typeof(CombatHUD), "BombingUI");
    private static readonly FieldInfo Station = AccessTools.Field(typeof(HUDBombingState), "weaponStation");
    private static readonly FieldInfo Drag = AccessTools.Field(typeof(HUDBombingState), "dragCoef");
    private static readonly FieldInfo FinArea = AccessTools.Field(typeof(HUDBombingState), "finArea");
    private static readonly FieldInfo Mass = AccessTools.Field(typeof(HUDBombingState), "mass");
    private static readonly FieldInfo Impact = AccessTools.Field(typeof(HUDBombingState), "ccipImpactPoint");
    private static readonly FieldInfo LastCalculation = AccessTools.Field(typeof(HUDBombingState), "lastCCIPCheck");
    private static readonly FieldInfo HeightFuse = AccessTools.Field(typeof(OpticalSeekerBomb), "altitudeFuseHeight");
    private static readonly FieldInfo TimeFuse = AccessTools.Field(typeof(OpticalSeeker), "timeFuse");
    private static readonly GlobalPosition InvalidPoint = new(float.NaN, float.NaN, float.NaN);

    private GameObject calculatorRoot;
    private HUDBombingState calculator;
    private Aircraft aircraft;
    private WeaponStation selected;
    private WeaponInfo weapon;
    private Mode mode;
    private readonly BombFuseStatus fuse = new();
    private GlobalPosition impact = InvalidPoint;
    private float blastRadius, nextCalculation;
    private bool configured;

    internal bool Enabled { get; private set; }
    internal string Readout { get; private set; } = "";
    internal Vector2? Marker { get; private set; }
    internal bool InBlastArea { get; private set; }
    internal string FuseReadout => fuse.Readout;

    internal void ReportDetonation(Rigidbody body, bool armed) => fuse.ReportDetonation(body, armed);

    internal void Toggle()
    {
        Enabled = !Enabled;
        fuse.Observe(null);
        ResetSolution();
    }

    internal void Update(Camera camera, Aircraft pilotAircraft, IReadOnlyList<(Unit Unit, Rect Area, float Scale)> visibleUnits)
    {
        Marker = null;
        InBlastArea = false;
        var pilot = pilotAircraft && !pilotAircraft.disabled ? pilotAircraft : null;
        fuse.Observe(pilot);
        var station = pilot && pilot.weaponManager ? pilot.weaponManager.currentWeaponStation : null;
        var selectedWeapon = station?.WeaponInfo;
        if (!selectedWeapon || !(selectedWeapon.bomb || selectedWeapon.glideBomb))
        {
            ResetSolution();
            Readout = "CCIP  SELECT A BOMB";
            return;
        }

        if (selected != station || weapon != selectedWeapon || aircraft != pilot)
        {
            ResetSolution();
            aircraft = pilot;
            selected = station;
            weapon = selectedWeapon;
            mode = GetMode(weapon);
        }

        var name = string.IsNullOrWhiteSpace(weapon.weaponName) ? weapon.shortName : weapon.weaponName;
        Readout = $"CCIP  {(string.IsNullOrWhiteSpace(name) ? "BOMB" : name)}";
        if (mode == Mode.AutoFuse)
        {
            Readout += "  /  AUTO FUSE";
            return;
        }
        if (mode == Mode.Glide)
            Readout += "  /  GLIDE - BALLISTIC REF";
        if (mode == Mode.Airburst)
            Readout += "  /  AIRBURST - GROUND REF";
        if (selected.Ammo <= 0 || selected.SafetyIsOn(aircraft))
        {
            Readout += selected.Ammo <= 0 ? "  /  EMPTY" : "  /  SAFE";
            impact = InvalidPoint;
            nextCalculation = 0f;
            return;
        }

        var now = Time.unscaledTime;
        if ((!configured || !calculator) && now >= nextCalculation)
        {
            configured = Configure();
            nextCalculation = configured ? now : now + 0.5f;
        }
        if (!configured || !calculator || !aircraft.rb)
        {
            Readout += "  /  NO SOLUTION";
            return;
        }

        if (now >= nextCalculation)
        {
            LastCalculation.SetValue(calculator, float.NegativeInfinity);
            Impact.SetValue(calculator, InvalidPoint);
            calculator.CCIPTrajectory(aircraft);
            impact = (GlobalPosition)Impact.GetValue(calculator);
            nextCalculation = now + 0.1f;
        }
        if (!float.IsFinite(impact.x) || !float.IsFinite(impact.y) || !float.IsFinite(impact.z))
        {
            Readout += "  /  NO SOLUTION";
            return;
        }

        var point = impact.ToLocalPosition();
        var viewport = camera.WorldToViewportPoint(point);
        if (viewport.z <= camera.nearClipPlane || viewport.z > camera.farClipPlane ||
            viewport.x < 0f || viewport.x > 1f || viewport.y < 0f || viewport.y > 1f)
        {
            Readout += "  /  OUTSIDE VIEW";
            return;
        }

        var screen = new Vector2(viewport.x, 1f - viewport.y);
        Marker = screen;
        InBlastArea = mode == Mode.Impact && IsInBlastArea(point + Vector3.up * weapon.airburstHeight, screen, visibleUnits);
    }

    private static Mode GetMode(WeaponInfo info)
    {
        if (info.nuclear)
            return Mode.Airburst;
        if (info.weaponPrefab &&
            ((info.weaponPrefab.TryGetComponent<OpticalSeekerBomb>(out var bomb) && HeightFuse?.GetValue(bomb) is float height && height > 0f) ||
             (info.weaponPrefab.TryGetComponent<OpticalSeeker>(out var seeker) && TimeFuse?.GetValue(seeker) is float time && time > 0f)))
            return Mode.AutoFuse;
        return info.glideBomb ? Mode.Glide : Mode.Impact;
    }

    private bool Configure()
    {
        var hud = CombatHUD.i;
        var missile = weapon.weaponPrefab ? weapon.weaponPrefab.GetComponent<Missile>() : null;
        if (!missile || !float.IsFinite(weapon.massPerRound) || weapon.massPerRound <= 0f ||
            !hud || Prefab?.GetValue(hud) is not GameObject prefab || !prefab ||
            Station == null || Drag == null || FinArea == null || Mass == null || Impact == null || LastCalculation == null)
            return false;

        if (!calculatorRoot)
        {
            calculatorRoot = new GameObject("Thermal Camera CCIP");
            calculatorRoot.SetActive(false);
            calculator = Object.Instantiate(prefab, calculatorRoot.transform).GetComponent<HUDBombingState>();
        }
        if (!calculator)
            return false;

        Station.SetValue(calculator, selected);
        Drag.SetValue(calculator, missile.GetDragCoef(MathF.PI / 360f));
        FinArea.SetValue(calculator, missile.GetFinArea());
        Mass.SetValue(calculator, weapon.massPerRound);
        blastRadius = mode == Mode.Impact ? CombatAI.GetExclusionRadius(weapon) : 0f;
        return true;
    }

    private bool IsInBlastArea(Vector3 centre, Vector2 marker, IReadOnlyList<(Unit Unit, Rect Area, float Scale)> visibleUnits)
    {
        if (!(blastRadius > 0f))
            return false;

        var innerRadius = blastRadius * 0.65f;
        var squared = innerRadius * innerRadius;
        var start = centre + Vector3.up * 0.2f;
        var pixel = new Vector2(marker.x * Screen.width, marker.y * Screen.height);
        foreach (var (unit, area, boxScale) in visibleUnits)
        {
            if (!unit || unit == aircraft || unit.disabled || unit is Missile || !Hud.HighlightBox(area, Screen.width, Screen.height, boxScale).Contains(pixel) ||
                !unit.definition || weapon.armorTierEffectiveness < unit.definition.armorTier || unit.partLookup == null)
                continue;

            foreach (var part in unit.partLookup)
            {
                if (!part || part.hitPoints <= 0f || !part.TryGetComponent<Collider>(out var collider) || !collider.enabled)
                    continue;
                var bounds = collider.bounds;
                var surface = bounds.ClosestPoint(centre);
                if ((surface - centre).sqrMagnitude <= squared &&
                    !Physics.Linecast(start, Vector3.Lerp(surface, bounds.center, 0.04f),
                        PhysicsLayers.StaticsMask, QueryTriggerInteraction.Ignore))
                    return true;
            }
        }
        return false;
    }

    private void ResetSolution()
    {
        aircraft = null;
        selected = null;
        weapon = null;
        blastRadius = nextCalculation = 0f;
        configured = false;
        impact = InvalidPoint;
        Marker = null;
        InBlastArea = false;
        Readout = "";
    }

    public void Dispose()
    {
        fuse.Observe(null);
        if (calculatorRoot)
            Object.Destroy(calculatorRoot);
        calculatorRoot = null;
        calculator = null;
        ResetSolution();
    }
}
