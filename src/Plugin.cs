using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using HarmonyLib;
using NuclearOption.Effects;
using NuclearOption.MissionEditorScripts;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace ThermalCamera;

[BepInPlugin(Id, "Nuclear Option Thermal Camera", "0.1.0")]
[BepInProcess("NuclearOption.exe")]
public sealed class Plugin : BaseUnityPlugin
{
    internal const string Id = "local.nuclearoption.thermalcamera";
    private const float BaseFov = 52f;
    private const float MaxZoom = 200f;
    private static readonly FieldInfo CountermeasureStations = AccessTools.Field(typeof(CountermeasureManager), "countermeasureStations");
    private static readonly FieldInfo FlareAmmo = CountermeasureStations?.FieldType.GetGenericArguments()[0].GetField("ammo");
    private static Plugin instance;
    private static readonly AccessTools.FieldRef<DetailRenderer, Camera> DetailCamera =
        AccessTools.FieldRefAccess<DetailRenderer, Camera>("camera");
    private enum RenderMode { Detail, Long }

    private const float MinimumLongRange = 200000f;
    private readonly System.Collections.Generic.List<Terrain> mapTerrains = new();
    private RenderMode renderMode = RenderMode.Long;
    private bool restoreFog;
    private CameraSettings settings;
    private Camera sensor, source;
    private Aircraft aircraft;
    private RenderTexture feed;
    private bool whiteHot = true;
    private float modeChangedAt = float.NegativeInfinity;
    private Light nightFill, sceneSun;
    private ThermalPass pass;
    private Hud hud;
    private readonly BombSight bombSight = new();
    private readonly ContactLock contact = new();
    private readonly AirframeView airframe = new();
    private readonly MfdFeed mfd = new();
    private (string Name, string Details) contactReadout;
    private readonly List<ContactBox> contactBoxes = new();
    private readonly HashSet<Unit> selectionOnly = new();
    private Aircraft selectionAircraft;
    private Unit stockTarget;
    private Harmony harmony;
    private float zoom = 1f, desiredZoom = 1f, yaw, pitch, oldLod;
    private float slantRange, nextRange, nextFrame, mfdZoom = 1f;
    private readonly Action<MfdMarks> drawMfd;
    private Unit framedTarget;
    private float? noseHeading;

    public Plugin() => drawMfd = DrawHud;
    private bool rangeOverride, lockPressed, unlockPressed, selectPressed;
    private GlobalPosition? groundLock;
    private Quaternion aim;
    private Vector2 slew;
    private CursorLockMode oldLock;
    private bool oldCursor;
    private bool boxesEnabled = true;
    private bool fullscreen;

    private void Awake()
    {
        instance = this;
        settings = new CameraSettings(Config);

        harmony = new Harmony(Id);
        harmony.Patch(AccessTools.Method(typeof(ScriptableRenderer), "AddRenderPasses"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(EnqueueSensorPass)));
        harmony.Patch(AccessTools.Method(typeof(DetailRenderer), "LateUpdate"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(UseSensorDetailCamera)),
            finalizer: new HarmonyMethod(typeof(Plugin), nameof(RestoreDetailCamera)));
        harmony.Patch(AccessTools.Method(typeof(TreeRenderer), nameof(TreeRenderer.UpdatePositions)),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(ExtendTreeRange)),
            finalizer: new HarmonyMethod(typeof(Plugin), nameof(RestoreTreeRange)));
        harmony.Patch(AccessTools.Method(typeof(Missile.Warhead), nameof(Missile.Warhead.Detonate)),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(ReadFuseResult)));
        harmony.Patch(AccessTools.Method(typeof(UnitRegistry), "RegisterUnit"),
            postfix: new HarmonyMethod(typeof(Plugin), nameof(Registered)));
        harmony.Patch(AccessTools.Method(typeof(UnitRegistry), "UnregisterUnit"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(Unregistered)));
        foreach (var type in new[] { typeof(ExplosionAudio), typeof(MushroomCloud) })
            harmony.Patch(AccessTools.Method(type, "Start"), prefix: new HarmonyMethod(typeof(Plugin), nameof(TrackEffects)));
        var viewInput = new HarmonyMethod(typeof(Plugin), nameof(IsolateViewAxes));
        foreach (var cameraState in new[] { typeof(CameraCockpitState), typeof(CameraChaseState),
            typeof(CameraFreeState), typeof(CameraControlledState), typeof(CameraTVState), typeof(CameraSelectionState) })
            harmony.Patch(AccessTools.Method(cameraState, nameof(CameraBaseState.UpdateState)), transpiler: viewInput);
        harmony.Patch(AccessTools.Method(typeof(CameraOrbitState), "Inputs"), transpiler: viewInput);

        harmony.Patch(AccessTools.Method(typeof(CombatHUD), "TargetSelect"),
            prefix: new HarmonyMethod(typeof(Plugin), nameof(SelectInThermal)));

        RenderPipelineManager.beginCameraRendering += BeginCamera;
        RenderPipelineManager.endCameraRendering += EndCamera;
        SceneManager.activeSceneChanged += SceneChanged;
        Logger.LogInfo($"Thermal Camera ready. Toggle {settings.Fullscreen} in a mission.");
    }

    private void Update()
    {
        if (selectionOnly.Count != 0)
            PruneThermalSelections();
        var gameCamera = CameraStateManager.i?.mainCamera;
        const CursorFlags blocked = CursorFlags.GameMenu | CursorFlags.Loading | CursorFlags.Chat | CursorFlags.Dialogue;
        var available = gameCamera && gameCamera.isActiveAndEnabled && !gameCamera.orthographic &&
            (GameManager.gameState is GameState.SinglePlayer or GameState.Multiplayer) &&
            !GameplayUI.GameIsPaused && !InputFieldChecker.InsideInputField && (CursorManager.GetFlags() & blocked) == 0;

        if (sensor && (!available || gameCamera != source))
        {
            Close();
            return;
        }
        if (mfd.Active && !InCockpit())
        {
            mfd.Close();
            if (!fullscreen)
                Close();
        }
        if (fullscreen && (!Application.isFocused || Input.GetKeyDown(KeyCode.Escape)))
        {
            LeaveFullscreen();
            return;
        }
        if (!available || !Application.isFocused)
            return;

        try
        {
            if ((Input.GetKeyDown(settings.Mfd) || Input.GetKeyDown(settings.Fullscreen)) &&
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
            {
                AircraftActionsReport.i?.ReportText("THERMAL REQUIRES DIRECTX 11 - RESTART WITH -force-d3d11", 5f);
                return;
            }
            if (Input.GetKeyDown(settings.Mfd))
                ToggleMfd(gameCamera);
            if (Input.GetKeyDown(settings.Fullscreen))
            {
                if (fullscreen)
                    LeaveFullscreen();
                else
                    Open(gameCamera);
            }
        }
        catch (Exception error)
        {
            Logger.LogError(error);
            Close();
            return;
        }
        if (!sensor)
            return;
        if (Input.GetKeyDown(KeyCode.F8))
            ToggleDetail();

        var input = GameManager.playerInput;
        unlockPressed |= input != null && (input.GetButtonTimedPressUp("Cancel", 0f, PlayerSettings.pressDelay) ||
            input.GetButtonTimedPressDown("Cancel", PlayerSettings.pressDelay));
        if (Input.GetKeyDown(settings.Boxes))
            ToggleBoxes();
        if (!fullscreen)
            return;
        if (Input.GetKeyDown(settings.Ccip))
            bombSight.Toggle();

        var mouse = new Vector2(Input.GetAxisRaw("Mouse X"), -Input.GetAxisRaw("Mouse Y"));
        if (mouse.sqrMagnitude > 0.0001f)
            slew += mouse * (settings.Sensitivity.Value / Mathf.Pow(zoom, 0.84f));
        lockPressed |= Input.GetMouseButtonDown(2);
        desiredZoom = Mathf.Clamp(desiredZoom * Mathf.Pow(1.28f, Input.mouseScrollDelta.y), 1f, MaxZoom);
    }

    private static bool InCockpit()
    {
        var manager = CameraStateManager.i;
        return manager && manager.currentState == manager.cockpitState &&
            GameManager.GetLocalAircraft(out var local) && local == manager.followingUnit;
    }

    private void ToggleMfd(Camera main)
    {
        if (mfd.Active)
        {
            mfd.Close();
            if (!fullscreen)
                Close();
            return;
        }
        if (!InCockpit() || !GameManager.GetLocalAircraft(out var local))
        {
            Logger.LogInfo("The thermal MFD requires your aircraft's cockpit and a Target MFD.");
            AircraftActionsReport.i?.ReportText("THERMAL MFD REQUIRES COCKPIT VIEW", 2.5f);
            return;
        }
        var number = settings.MfdNumber.Value;
        if (!mfd.Attach(local, number, out var available))
        {
            Logger.LogInfo($"Target MFD {number} unavailable on {local.unitName}; available screens: {available}.");
            AircraftActionsReport.i?.ReportText($"THERMAL MFD {number} UNAVAILABLE", 2.5f);
            return;
        }
        if (!sensor)
            StartSensor(main);
        ResizeFeed();
        mfd.Update(feed, hud, drawMfd, true, sensor.aspect);
    }

    private void ToggleBoxes()
    {
        boxesEnabled = !boxesEnabled;
        pass.BoxesEnabled = boxesEnabled;
    }

    private void Open(Camera main)
    {
        oldCursor = Cursor.visible;
        oldLock = Cursor.lockState;
        fullscreen = true;
        Cursor.visible = false;
        Cursor.lockState = CursorLockMode.Locked;
        if (!sensor)
            StartSensor(main);
        ResizeFeed();
    }

    private void LeaveFullscreen()
    {
        RestoreCursor();
        if (!mfd.Active)
            Close();
    }

    private void RestoreCursor()
    {
        if (!fullscreen)
            return;
        fullscreen = false;
        selectPressed = false;
        Cursor.lockState = oldLock;
        Cursor.visible = oldCursor;
    }

    private void StartSensor(Camera main)
    {
        source = main;
        GameManager.GetLocalAircraft(out aircraft);
        airframe.Bind(aircraft);
        zoom = desiredZoom;
        aim = Heading(main.transform.forward);
        SetAngles(aim);
        groundLock = null;
        contact.Clear();
        stockTarget = null;
        contactBoxes.Clear();
        contactReadout = default;
        slew = Vector2.zero;
        lockPressed = unlockPressed = selectPressed = false;
        slantRange = nextRange = 0;
        noseHeading = null;
        pass ??= new ThermalPass();
        nextFrame = 0;
        pass.BoxesEnabled = boxesEnabled;
        pass.SampleContacts = fullscreen && settings.ContactCard.Value;
        pass.LowLight = SceneDarkness();
        hud ??= new Hud();
        sensor = new GameObject("Nuclear Option Thermal Sensor").AddComponent<Camera>();
        sensor.enabled = false;
        sensor.CopyFrom(main);
        sensor.enabled = false;
        sensor.tag = "Untagged";
        sensor.clearFlags = CameraClearFlags.Skybox;
        sensor.backgroundColor = new Color(0.55f, 0.55f, 0.55f);
        var ignored = PhysicsLayers.CockpitMask | PhysicsLayers.HUDMask | PhysicsLayers.UIMask | PhysicsLayers.PreviewRenderMask;
        sensor.cullingMask = (main.cullingMask | PhysicsLayers.EffectsMask) & ~ignored;
        sensor.nearClipPlane = aircraft ? 0.25f : Mathf.Max(0.2f, main.nearClipPlane);
        ApplyDetailDistances();
        sensor.allowHDR = true;
        sensor.allowMSAA = sensor.allowDynamicResolution = false;
        var fill = new GameObject("Thermal Camera Low Light Fill");
        fill.transform.SetParent(sensor.transform, false);
        nightFill = fill.AddComponent<Light>();
        nightFill.enabled = false;
        nightFill.type = LightType.Directional;
        nightFill.color = Color.white;
        nightFill.shadows = LightShadows.None;
        var urp = sensor.GetUniversalAdditionalCameraData();
        urp.renderPostProcessing = false;
        urp.volumeLayerMask = 0;
        urp.renderShadows = false;
        urp.requiresColorOption = urp.requiresDepthOption = CameraOverrideOption.Off;
        urp.antialiasing = AntialiasingMode.None;
        ResizeFeed();
        FollowLatestStockTarget(StockTargets(), aircraft ? aircraft.NetworkHQ : null);
        var position = SourcePosition();
        aim = AimWithGroundLock(position);
        sensor.transform.SetPositionAndRotation(position, aim);
        sensor.enabled = true;
        Logger.LogInfo($"Sensor opened at {sensor.farClipPlane / 1000f:0} km.");
    }

    private void ResizeFeed()
    {
        var size = fullscreen ? new Vector2(Screen.width, Screen.height) : mfd.Size;
        var width = settings.Resolution.Value;
        var height = width;
        var aspect = size.y > 0 && size.x > 0 ? size.x / size.y : 16f / 9;
        if (feed && feed.width == width && feed.IsCreated())
        {
            if (!Mathf.Approximately(sensor.aspect, aspect)) sensor.aspect = aspect;
            return;
        }
        if (feed)
        {
            sensor.targetTexture = null;
            feed.Release();
            Destroy(feed);
        }
        feed = new RenderTexture(width, height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { name = "Thermal Camera Feed", antiAliasing = 1 };
        if (!feed.Create())
            throw new InvalidOperationException("Cannot allocate the thermal render target.");
        sensor.targetTexture = feed;
        sensor.rect = new Rect(0, 0, 1, 1);
        sensor.aspect = aspect;
        pass.Bind(feed);
        pass.Objects.Open();
    }

    private void LateUpdate()
    {
        if (!sensor || !source)
            return;

        ResizeFeed();
        var position = SourcePosition();
        var now = Time.unscaledTime;
        var due = now >= nextFrame;
        var renderMfd = mfd.Visible && due;
        sensor.enabled = due && (fullscreen || renderMfd);
        if (sensor.enabled)
        {
            var interval = 1f / settings.RefreshHz.Value;
            nextFrame = Mathf.Max(nextFrame + interval, now + .5f * interval);
        }
        var hq = aircraft ? aircraft.NetworkHQ : null;
        var stockTargets = StockTargets();
        if (unlockPressed)
        {
            contact.Clear();
            groundLock = null;
            slew = Vector2.zero;
            lockPressed = selectPressed = false;
        }
        FollowLatestStockTarget(stockTargets, hq, acquire: !unlockPressed);
        unlockPressed = false;
        var visible = pass.Contacts;
        var centred = fullscreen && (settings.ContactCard.Value || lockPressed || selectPressed)
            ? ContactLock.CentreContact(visible, sensor, Screen.width, Screen.height)
            : SingleTarget(stockTargets);
        if (lockPressed)
        {
            ChangeLock(position, boxesEnabled ? centred : null, stockTargets, hq);
            lockPressed = false;
        }
        if (selectPressed)
        {
            selectPressed = false;
            if (boxesEnabled && centred && SelectStockContact(centred, stockTargets, hq))
            {
                selectionAircraft = aircraft;
                selectionOnly.Add(centred);
            }
        }
        contact.Update(visible, hq, contact.Target && stockTargets?.Contains(contact.Target) == true);
        contactReadout = settings.ContactCard.Value ? contact.Readout(centred, position, hq) : default;
        pass.SampleContacts = (fullscreen && (bombSight.Enabled || settings.ContactCard.Value)) || contact.Point.HasValue;
        var goal = AimWithGroundLock(position);
        var damping = 1f - Mathf.Exp(-24f * Time.unscaledDeltaTime);
        aim = contact.Point.HasValue ? goal : Quaternion.Slerp(aim, goal, damping);
        var target = !fullscreen ? SingleTarget(stockTargets) : null;
        var renderAim = aim;
        zoom = Mathf.Lerp(zoom, desiredZoom, damping);
        if (Mathf.Abs(zoom - desiredZoom) < 0.005f)
            zoom = desiredZoom;

        var renderZoom = zoom;
        if (!fullscreen)
        {
            if (target && hq && hq.TryGetKnownPosition(target, out var known))
            {
                var offset = known.ToLocalPosition() - position;
                if (offset.sqrMagnitude > 1f)
                    renderAim = Quaternion.LookRotation(offset);
                if (renderMfd || target != framedTarget)
                {
                    var targetZoom = Mathf.Clamp(.85f * offset.magnitude * Mathf.Tan(BaseFov * Mathf.Deg2Rad * .5f) * Mathf.Min(1, sensor.aspect) / Mathf.Max(1, target.maxRadius), 1, MaxZoom);
                    mfdZoom = target == framedTarget ? Mathf.Lerp(mfdZoom, targetZoom, damping) : targetZoom;
                }
                framedTarget = target;
            }
            else
            {
                mfdZoom = zoom;
                framedTarget = null;
            }
            renderZoom = mfdZoom;
        }
        sensor.fieldOfView = 2f * Mathf.Rad2Deg * Mathf.Atan(Mathf.Tan(BaseFov * 0.5f * Mathf.Deg2Rad) / renderZoom);
        sensor.transform.SetPositionAndRotation(position, renderAim);
        if (aircraft)
        {
            var targetHeading = Mathf.DeltaAngle(renderAim.eulerAngles.y, aircraft.transform.eulerAngles.y);
            var blend = 1f - Mathf.Exp(-7f * Time.unscaledDeltaTime);
            var current = noseHeading ?? targetHeading;
            if (Mathf.Abs(Mathf.DeltaAngle(current, targetHeading)) > 0.3f)
                current = Mathf.LerpAngle(current, targetHeading, blend);
            noseHeading = Mathf.DeltaAngle(0f, current);
        }
        else
            noseHeading = null;
        if (fullscreen || mfd.Visible)
        {
            pass.Objects.Sample(sensor, aircraft, pass.BoxesEnabled || pass.SampleContacts, renderZoom);
            contactBoxes.Clear();
            if (boxesEnabled)
                foreach (var (unit, area, boxScale) in pass.Contacts)
                    contactBoxes.Add(new ContactBox(area, boxScale, unit && !unit.disabled &&
                        (unit == contact.Target || stockTargets?.Contains(unit) == true),
                        unit && hq && (unit.NetworkHQ == hq || hq.IsTargetBeingTracked(unit)),
                        unit && hq && unit.NetworkHQ == hq));
        }
        if (now >= nextRange)
        {
            slantRange = Measure(position, renderAim, out _, out var distance) ? distance : 0f;
            nextRange = now + 0.12f;
        }
        if ((fullscreen || renderMfd) && bombSight.Enabled)
        {
            GameManager.GetLocalAircraft(out var localAircraft);
            bombSight.Update(sensor, localAircraft, pass.Contacts);
        }
        if (mfd.Active)
            mfd.Update(feed, hud, drawMfd, renderMfd || boxesEnabled, sensor.aspect);
    }

    private static Unit SingleTarget(List<Unit> targets)
    {
        Unit single = null;
        if (targets != null)
            foreach (var unit in targets)
            {
                if (!unit || unit.disabled)
                    continue;
                if (single)
                    return null;
                single = unit;
            }
        return single;
    }

    private List<Unit> StockTargets() => aircraft && !aircraft.disabled && aircraft.weaponManager
        ? aircraft.weaponManager.GetTargetList() : null;

    private void PruneThermalSelections()
    {
        if (!GameManager.GetLocalAircraft(out var local) || local != selectionAircraft ||
            !local.weaponManager)
        {
            selectionOnly.Clear();
            selectionAircraft = null;
            return;
        }

        var targets = local.weaponManager.GetTargetList();
        selectionOnly.RemoveWhere(unit => !unit || unit.disabled || !targets.Contains(unit));
    }

    private static bool SelectInThermal(CombatHUD __instance)
    {
        var owner = instance;
        if (owner?.fullscreen != true || !owner.sensor || __instance.aircraft != owner.aircraft)
            return true;
        owner.selectPressed = true;
        return false;
    }

    private void FollowLatestStockTarget(List<Unit> targets, FactionHQ hq, bool acquire = true)
    {
        if (!settings.FollowStockTarget.Value || targets == null || !hq)
            return;
        foreach (var target in targets)
        {
            if (!target || target.disabled)
                continue;
            if (target == stockTarget)
                return;
            if (!hq.TryGetKnownPosition(target, out var point))
                continue;
            stockTarget = target;
            if (acquire && contact.Target != target && !selectionOnly.Contains(target))
            {
                groundLock = null;
                contact.Acquire(target, point, hq);
            }
            return;
        }
        stockTarget = null;
    }

    private void ChangeLock(Vector3 position, Unit centred, List<Unit> targets, FactionHQ hq)
    {
        if (centred && centred != contact.Target)
        {
            groundLock = null;
            contact.Acquire(centred, ContactLock.Position(centred).ToGlobalPosition(), hq);
            SelectStockContact(centred, targets, hq);
        }
        else if (contact.Point.HasValue)
        {
            if (!contact.Target || targets?.Contains(contact.Target) != true)
                contact.Clear();
        }
        else if (groundLock.HasValue)
            groundLock = null;
        else if (Measure(position, aim, out var point, out _))
            groundLock = point.ToGlobalPosition();
    }

    private bool SelectStockContact(Unit target, List<Unit> targets, FactionHQ hq)
    {
        var stockHud = CombatHUD.i;
        var selector = TargetListSelector.i;
        if (targets == null || targets.Count >= 128 || targets.Contains(target) || !hq || !hq.IsTargetBeingTracked(target) ||
            !target.definition || !stockHud || stockHud.aircraft != aircraft || !stockHud.MarkerExists(target) || !selector || selector.CheckExclusions(target))
            return false;

        stockHud.SelectUnit(target);
        return targets.Contains(target);
    }

    private Quaternion AimWithGroundLock(Vector3 position)
    {
        var goal = Quaternion.Euler(pitch, yaw, 0f);
        if (contact.Point is GlobalPosition tracked)
        {
            slew = Vector2.zero;
            var vector = tracked.ToLocalPosition() - position;
            if (vector.sqrMagnitude > 0.25f)
            {
                goal = Heading(vector);
                SetAngles(goal);
            }
            return goal;
        }
        if (groundLock.HasValue)
        {
            var direction = groundLock.Value.ToLocalPosition() - position;
            if (direction.sqrMagnitude > 0.25f)
            {
                goal = Heading(direction);
                SetAngles(goal);
            }
        }
        if (slew == Vector2.zero)
            return goal;

        var targetYaw = Mathf.Repeat(yaw + slew.x, 360f);
        var targetPitch = Mathf.Clamp(pitch + slew.y, -89f, 89f);
        slew = Vector2.zero;
        var moved = Quaternion.Euler(targetPitch, targetYaw, 0f);
        if (groundLock.HasValue)
        {
            if (!Measure(position, moved, out var point, out _))
                return goal;
            groundLock = point.ToGlobalPosition();
        }
        yaw = targetYaw;
        pitch = targetPitch;
        return moved;
    }

    private Vector3 SourcePosition() => aircraft && !aircraft.disabled ? airframe.Position() : source.transform.position;

    private bool Measure(Vector3 position, Quaternion orientation, out Vector3 point, out float distance)
    {
        var ray = new Ray(position, orientation * Vector3.forward);
        if (Physics.Raycast(ray, out var hit, sensor.farClipPlane,
            PhysicsLayers.StaticsMask | PhysicsLayers.WaterMask, QueryTriggerInteraction.Ignore))
        {
            point = hit.point;
            distance = hit.distance;
            return true;
        }
        distance = 0f;
        var water = ray.direction.y < 0f && Datum.WaterPlane().Raycast(ray, out distance) &&
            distance <= sensor.farClipPlane;
        point = water ? ray.GetPoint(distance) : Vector3.zero;
        return water;
    }

    private static Quaternion Heading(Vector3 direction)
    {
        direction.Normalize();
        var heading = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
        var elevation = Mathf.Asin(Mathf.Clamp(direction.y, -1f, 1f)) * Mathf.Rad2Deg;
        return Quaternion.Euler(Mathf.Clamp(-elevation, -89f, 89f), heading, 0f);
    }

    private void SetAngles(Quaternion rotation)
    {
        yaw = rotation.eulerAngles.y;
        pitch = Mathf.DeltaAngle(0f, rotation.eulerAngles.x);
    }

    private void BeginCamera(ScriptableRenderContext _, Camera camera)
    {
        if (camera != sensor)
            return;
        RestoreLod();
        airframe.Hide();
        pass.Objects.Prepare();
        restoreFog = RenderSettings.fog;
        if (restoreFog)
            RenderSettings.fog = false;
        oldLod = QualitySettings.lodBias;
        rangeOverride = true;
        QualitySettings.lodBias = oldLod * (fullscreen ? settings.Lod.Value : 1f);
        pass.LowLight = Mathf.Lerp(pass.LowLight, SceneDarkness(), 1f - Mathf.Exp(-4f * Time.unscaledDeltaTime));
        if (nightFill && pass.LowLight > 0.01f)
        {
            sceneSun = RenderSettings.sun;
            nightFill.transform.rotation = Quaternion.Euler(42f, 135f, 0f);
            nightFill.intensity = 0.16f * pass.LowLight;
            nightFill.enabled = true;
            RenderSettings.sun = nightFill;
        }
    }

    private static float SceneDarkness()
    {
        var level = NetworkSceneSingleton<LevelInfo>.i;
        return level ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.26f, 0.025f, level.GetAmbientLight())) : 0f;
    }

    private void EndCamera(ScriptableRenderContext _, Camera camera)
    {
        if (camera != sensor) return;
        RestoreLod();
        pass.Finish(whiteHot);
    }

    private void RestoreLod()
    {
        airframe.Restore();
        if (restoreFog)
        {
            RenderSettings.fog = true;
            restoreFog = false;
        }
        if (!rangeOverride)
            return;
        if (nightFill && nightFill.enabled)
        {
            RenderSettings.sun = sceneSun;
            nightFill.enabled = false;
            sceneSun = null;
        }
        QualitySettings.lodBias = oldLod;
        rangeOverride = false;
    }

    private static void EnqueueSensorPass(ScriptableRenderer __instance, ref RenderingData renderingData)
    {
        var owner = instance;
        if (owner?.sensor && renderingData.cameraData.camera == owner.sensor)
        {
            if (owner.pass.Water != null) __instance.EnqueuePass(owner.pass.Water);
            __instance.EnqueuePass(owner.pass);
        }
    }

    private void ToggleDetail()
    {
        renderMode = renderMode == RenderMode.Long ? RenderMode.Detail : RenderMode.Long;
        ApplyDetailDistances();
        modeChangedAt = Time.unscaledTime;
        Logger.LogInfo($"Thermal render mode: {ModeLabel}.");
    }

    private float ModePulse(float now)
    {
        var remaining = 1f - Mathf.Clamp01((now - modeChangedAt) / 1.8f);
        return remaining * remaining;
    }

    private string ModeLabel => renderMode == RenderMode.Long ? "LONG" : "DETAIL";

    private void ApplyDetailDistances()
    {
        sensor.useOcclusionCulling = renderMode == RenderMode.Detail;
        sensor.farClipPlane = renderMode == RenderMode.Long
            ? MapDrawDistance()
            : Mathf.Max(source.farClipPlane, settings.Range.Value);
        if (renderMode == RenderMode.Long)
        {
            sensor.layerCullDistances = new float[32];
            return;
        }

        var distances = source.layerCullDistances;
        var multiplier = settings.Lod.Value * 2f;
        for (var i = 0; i < distances.Length; i++)
            if (distances[i] > 0f)
                distances[i] = Mathf.Min(sensor.farClipPlane, distances[i] * multiplier);
        ApplyObjectDistance(distances, PhysicsLayers.CockpitAndExternal);
        ApplyObjectDistance(distances, PhysicsLayers.Ships);
        sensor.layerCullDistances = distances;
    }

    private float MapDrawDistance()
    {
        Terrain.GetActiveTerrains(mapTerrains);
        var position = sensor.transform.position;
        var distance = MinimumLongRange;
        foreach (var terrain in mapTerrains)
        {
            if (!terrain || !terrain.terrainData)
                continue;
            var bounds = terrain.terrainData.bounds;
            var offset = bounds.center + terrain.transform.position - position;
            var farthestCorner = new Vector3(Mathf.Abs(offset.x), Mathf.Abs(offset.y), Mathf.Abs(offset.z)) + bounds.extents;
            distance = Mathf.Max(distance, farthestCorner.magnitude + 100f);
        }
        return distance;
    }

    private void ApplyObjectDistance(float[] distances, int layer)
    {
        if (distances[layer] == 0f)
            distances[layer] = Mathf.Min(sensor.farClipPlane, 42000f);
    }

    private static void UseSensorDetailCamera(DetailRenderer __instance, out Camera __state)
    {
        __state = DetailCamera(__instance);
        if (instance is { fullscreen: true } owner && owner.sensor && owner.sensor.enabled)
            DetailCamera(__instance) = owner.sensor;
    }

    private static void RestoreDetailCamera(DetailRenderer __instance, Camera __state) =>
        DetailCamera(__instance) = __state;

    private static void ExtendTreeRange(TreeRenderer __instance, out float __state)
    {
        __state = __instance.TreeRangeMultiplier;
        if (instance is { renderMode: RenderMode.Detail } owner && owner.sensor)
            __instance.TreeRangeMultiplier = Mathf.Max(__state, DetailSettings.TreeRangeMultiplierMax);
    }

    private static void RestoreTreeRange(TreeRenderer __instance, float __state) =>
        __instance.TreeRangeMultiplier = __state;

    private static IEnumerable<CodeInstruction> IsolateViewAxes(IEnumerable<CodeInstruction> instructions)
    {
        var original = AccessTools.Method(typeof(Rewired.Player), nameof(Rewired.Player.GetAxis), new[] { typeof(string) });
        var replacement = AccessTools.Method(typeof(Plugin), nameof(ReadViewAxis));
        foreach (var instruction in instructions)
        {
            if (Equals(instruction.operand, original))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = replacement;
            }
            yield return instruction;
        }
    }

    private static float ReadViewAxis(Rewired.Player player, string action) =>
        instance?.fullscreen == true && action is ("Pan View" or "Tilt View" or "Zoom View" or "FOV")
            ? 0f : player.GetAxis(action);

    private static void ReadFuseResult(Rigidbody rb, bool armed) => instance?.bombSight.ReportDetonation(rb, armed);

    private static void TrackEffects(MonoBehaviour __instance) => instance?.pass?.Objects.Explosion(__instance.transform);
    private static void Registered(Unit __0) => instance?.pass?.Objects.Register(__0);
    private static void Unregistered(Unit __0) => instance?.pass?.Objects.Remove(__0);


    private static string FlareReadout(CountermeasureManager manager)
    {
        if (manager == null)
            return "—";
        if (CountermeasureStations?.GetValue(manager) is System.Collections.IList stations)
        {
            if (stations.Count == 0)
                return "0";
            if (FlareAmmo?.GetValue(stations[0]) is int ammo)
                return ammo.ToString();
        }
        return $"{manager.GetFlareAmmoProportion():0%}";
    }

    private void OnGUI()
    {
        if (fullscreen && sensor && feed && Event.current.type == EventType.Repaint)
            DrawHud(null);
    }

    private void DrawHud(MfdMarks panel)
    {
        if (!sensor || !feed)
            return;
        var angles = sensor.transform.eulerAngles;
        var aircraftPitch = aircraft ? Mathf.Asin(Mathf.Clamp(aircraft.transform.forward.y, -1f, 1f)) * Mathf.Rad2Deg : 0f;
        var state = contact.Point.HasValue ? $"CONTACT {contact.State}" :
            groundLock.HasValue ? "GROUND STABILIZED" : "GYRO STABILIZED";
        state += $" / {ModeLabel}";
        var station = aircraft && aircraft.weaponManager ? aircraft.weaponManager.currentWeaponStation : null;
        var weapon = station?.WeaponInfo ? $"{station.WeaponInfo.weaponName} / {station.Ammo}" : "NO WEAPON / 0";
        var targets = StockTargets();
        var count = 0;
        if (targets != null)
            foreach (var target in targets)
                if (target && !target.disabled)
                    count++;
        var altitude = (aircraft ? aircraft.transform.position : sensor.transform.position).ToGlobalPosition().y;
        var bank = aircraft ? Mathf.DeltaAngle(0f, aircraft.transform.eulerAngles.z) : 0f;
        var flares = FlareReadout(aircraft ? aircraft.countermeasureManager : null);
        hud.Draw(feed, contactBoxes, fullscreen ? zoom : mfdZoom, angles.y, -Mathf.DeltaAngle(0f, angles.x), slantRange,
            sensor.farClipPlane, state, bombSight, contactReadout, weapon, flares, count, altitude, bank, aircraftPitch, noseHeading, ModePulse(Time.unscaledTime), panel);
    }

    private void SceneChanged(Scene before, Scene after)
    {
        Close();
        selectionOnly.Clear();
        selectionAircraft = null;
    }

    private void Close()
    {
        RestoreCursor();
        mfd.Close();
        contact.Clear();
        contactBoxes.Clear();
        stockTarget = null;
        pass?.Release();
        bombSight.Dispose();
        RestoreLod();
        if (sensor)
        {
            sensor.enabled = false;
            sensor.targetTexture = null;
            Destroy(sensor.gameObject);
        }
        if (feed)
        {
            feed.Release();
            Destroy(feed);
        }
        if (source)
            Logger.LogInfo("Sensor closed.");
        nightFill = null;
        sensor = source = null;
        feed = null;
        aircraft = null;
        airframe.Bind(null);
    }

    private void OnDestroy()
    {
        Close();
        RenderPipelineManager.beginCameraRendering -= BeginCamera;
        RenderPipelineManager.endCameraRendering -= EndCamera;
        SceneManager.activeSceneChanged -= SceneChanged;
        harmony?.UnpatchSelf();
        pass?.Dispose();
        hud?.Dispose();
        instance = null;
    }
}
