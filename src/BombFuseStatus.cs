using UnityEngine;

namespace ThermalCamera;

internal sealed class BombFuseStatus
{
    private Aircraft pilot;
    private Missile last;
    private string name, result;
    private float expires;

    internal string Readout
    {
        get
        {
            if (result != null && Time.time < expires)
                return result;
            if (!last || last.disabled)
                return "";
            var state = last.LocalSim ? (last.IsArmed() ? "ARMED" : "UNARMED") : "IN FLIGHT";
            return $"LAST  {name}  /  {state}";
        }
    }

    internal void Observe(Aircraft aircraft)
    {
        if (ReferenceEquals(pilot, aircraft))
            return;
        if (pilot)
            pilot.onRegisterMissile -= Released;
        pilot = aircraft;
        last = null;
        result = null;
        if (!pilot)
            return;

        pilot.onRegisterMissile += Released;
        var units = UnitRegistry.allUnits;
        for (var i = units.Count - 1; i >= 0 && !last; --i)
            if (units[i] is Missile missile && missile && !missile.disabled && missile.ownerID == pilot.persistentID)
                Released(missile);
    }

    private void Released(Missile missile)
    {
        var info = missile.GetWeaponInfo();
        if (!info || !info.nuclear || !(info.bomb || info.glideBomb))
            return;
        last = missile;
        name = info.weaponName;
        result = null;
    }

    internal void ReportDetonation(Rigidbody body, bool armed)
    {
        if (!last || !body || last.rb != body)
            return;
        result = $"LAST  {name}  /  {(armed ? "BURST ARMED" : "DUD")}";
        expires = Time.time + 5f;
        last = null;
    }
}
