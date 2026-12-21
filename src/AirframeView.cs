using System.Collections.Generic;
using UnityEngine;

namespace ThermalCamera;

internal sealed class AirframeView
{
    private const float NoseClearance = 1f;
    private const float GroundClearance = 0.5f;
    private readonly List<Renderer> scratch = new();
    private readonly HashSet<Renderer> candidates = new();
    private readonly List<Renderer> hidden = new();
    private Aircraft aircraft;
    private Vector3 nose;
    private float nextRefresh;

    internal void Bind(Aircraft owner)
    {
        Restore();
        aircraft = owner;
        nextRefresh = 0f;
        candidates.Clear();
        if (!owner)
            return;

        var front = float.NegativeInfinity;
        nose = new Vector3(0f, 0f, owner.definition ? owner.definition.length * 0.5f : 0f);
        var toAirframe = owner.transform.worldToLocalMatrix;
        foreach (var part in owner.partLookup)
        {
            if (!part || part.IsDetached() || part.GetComponentInParent<RotorShaft>())
                continue;
            if (part.TryGetComponent<MeshCollider>(out var mesh) && !mesh.isTrigger && mesh.sharedMesh)
                Include(mesh.transform, mesh.sharedMesh.bounds);
            else if (part.TryGetComponent<BoxCollider>(out var box) && !box.isTrigger)
                Include(box.transform, new Bounds(box.center, box.size));
            else if (part.TryGetComponent<MeshRenderer>(out var renderer))
                Include(renderer.transform, renderer.localBounds);
        }
        nose.z += NoseClearance / owner.transform.TransformVector(Vector3.forward).magnitude;

        void Include(Transform part, Bounds bounds)
        {
            var local = toAirframe * part.localToWorldMatrix;
            var center = local.MultiplyPoint3x4(bounds.center);
            var half = bounds.extents;
            var tip = center.z + Mathf.Abs(local.m20) * half.x + Mathf.Abs(local.m21) * half.y + Mathf.Abs(local.m22) * half.z;
            if (tip <= front)
                return;
            front = tip;
            nose = new Vector3(0f, center.y, tip);
        }
    }

    internal Vector3 Position()
    {
        var position = aircraft.transform.TransformPoint(nose);
        if (aircraft.radarAlt < 8f && Physics.Raycast(position + Vector3.up * 3f, Vector3.down, out var ground, 3.5f,
            PhysicsLayers.StaticsMask | PhysicsLayers.ShipsMask, QueryTriggerInteraction.Ignore))
            position.y = Mathf.Max(position.y, ground.point.y + GroundClearance);
        return position;
    }

    private void Collect(Transform root)
    {
        root.GetComponentsInChildren(true, scratch);
        foreach (var renderer in scratch)
            if (renderer is MeshRenderer or SkinnedMeshRenderer)
                candidates.Add(renderer);
        scratch.Clear();
    }

    internal void Hide()
    {
        if (!aircraft)
            return;
        if (Time.unscaledTime >= nextRefresh)
        {
            candidates.Clear();
            Collect(aircraft.transform);
            foreach (var part in aircraft.partLookup)
                if (part && !part.IsDetached() && !part.transform.IsChildOf(aircraft.transform))
                    Collect(part.transform);
            nextRefresh = Time.unscaledTime + 1f;
        }
        foreach (var renderer in candidates)
        {
            if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy || renderer.forceRenderingOff)
                continue;
            hidden.Add(renderer);
            renderer.forceRenderingOff = true;
        }
    }

    internal void Restore()
    {
        foreach (var renderer in hidden)
            if (renderer)
                renderer.forceRenderingOff = false;
        hidden.Clear();
    }
}
