using System;
using System.Collections;
using System.Reflection;
using BepInEx;
using Cysharp.Threading.Tasks;
using NuclearOption.MissionEditorScripts;
using NuclearOption.SceneLoading;
using NuclearOption.SavedMission;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

[BepInPlugin("local.thermalcamera.check", "Thermal Unity Check", "1.0.0")]
[BepInDependency("local.nuclearoption.thermalcamera")]
public sealed class UnityCheck : BaseUnityPlugin
{
    private static UnityCheck test;
    private static BaseUnityPlugin Thermal;

    [System.Runtime.InteropServices.DllImport("Timing")]
    static extern void BeginTiming(IntPtr target);
    [System.Runtime.InteropServices.DllImport("Timing")]
    static extern double EndTiming(out ulong vs, out ulong ps, out ulong cs);

    private void Benchmark(Camera camera)
    {
        var target = camera.targetTexture;
        if (SystemInfo.graphicsMultiThreaded) return;
        var request = new RenderPipeline.StandardRequest { destination = target };
        for (int i = 0; i < 8; i++) RenderPipeline.SubmitRenderRequest(camera, request);
        var ptr = target.GetNativeTexturePtr();
        for (int j = 0; j < 3; j++)
        {
            BeginTiming(ptr);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var cpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
            for (int i = 0; i < 60; i++) RenderPipeline.SubmitRenderRequest(camera, request);
            var elapsed = timer.Elapsed.TotalMilliseconds;
            var used = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - cpu;
            var gpu = EndTiming(out var vs, out var ps, out var cs);
            Record($"BENCH {target.width}x{target.height} far {camera.farClipPlane} CPU process {used.TotalMilliseconds/60:F3} ms submit {elapsed/60:F3} ms GPU timeline {gpu/60:F3} ms VS {vs/60} PS {ps/60} CS {cs/60}");
        }
    }

    private void Awake()
    {
        test = this;
        Application.runInBackground = true;
        new Harmony("local.thermalcamera.check").Patch(AccessTools.Method("MainMenu:Start"),
            postfix: new HarmonyMethod(typeof(UnityCheck), nameof(StartCheck)));
    }

    private static void StartCheck()
    {
        var loaded = BepInEx.Bootstrap.Chainloader.PluginInfos["local.nuclearoption.thermalcamera"].Instance;
        Thermal = loaded ? loaded : (BaseUnityPlugin)new GameObject("Thermal check plugin").AddComponent(loaded.GetType());
        UnityEngine.Object.DontDestroyOnLoad(Thermal.gameObject);
        if (Environment.GetCommandLineArgs().Contains("-thermalMission")) test.MissionRun().Forget();
        else test.Run().Forget();
    }

    private async UniTask MissionRun()
    {
        try
        {
            Application.runInBackground = true;
            await UniTask.Delay(5000, ignoreTimeScale:true);
            var mission = MissionSaveLoad.LoadDefault();
            Record($"Mission {mission.LoadKey} {mission.MapKey}");
            MissionManager.SetMission(mission,false);
            NuclearOption.Networking.NetworkManagerNuclearOption.i.StartHost(new NuclearOption.Networking.HostOptions(NuclearOption.Networking.SocketType.Offline,GameState.SinglePlayer,mission.MapKey));
            await UniTask.Delay(11000,ignoreTimeScale:true);
            Record($"Units {UnitRegistry.allUnits.Count} main {Camera.main}");
            foreach (var cam in Camera.allCameras) Record($"{cam.name} {cam.depth} {cam.pixelWidth} {cam.pixelHeight} {cam.targetTexture}");
            Record(string.Join(",",UnitRegistry.allUnits.Where(u=>u is Aircraft or Ship or GroundVehicle).Select(u=>u.name).Distinct().Take(30)));
            var frames=MissionFrames();
            while(frames.MoveNext()) await UniTask.WaitForEndOfFrame(this);
        }
        catch(Exception e)
        {
            Record(e.ToString());
            Application.Quit(1);
        }
    }


    private IEnumerator MissionFrames()
    {
        var controller = CameraStateManager.i;
        var main = controller.mainCamera;
        controller.enabled = false;
        var end = new WaitForEndOfFrame();
        var ship = UnitRegistry.allUnits.First(u => u is Ship && u.name == "FleetCarrier1");
        var truck = UnitRegistry.allUnits.First(u => u is GroundVehicle);
        var sea = Datum.LocalSeaY;
        var peak = new Vector3(0,sea,0);
        for (int z=-48000;z<=48000;z+=800)
        for (int x=-48000;x<=48000;x+=800)
            if (Physics.Raycast(new Vector3(x,sea+6000,z),Vector3.down,out var h,6000,PhysicsLayers.StaticsMask) && h.point.y>peak.y) peak=h.point;
        Record($"Origin {Datum.originPosition} summit {peak} ship {ship.transform.position}");
        var plugin = Thermal.GetType();
        var screen = new Texture2D(Screen.width,Screen.height,TextureFormat.RGB24,false);
        var visible = new RenderTexture(screen.width,screen.height,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);
        var folder = "MissionFrames";
        System.IO.Directory.CreateDirectory(folder);
        void Save(string name)
        {
            var min=1f;
            var max=0f;
            var chroma=0f;
            for(int y=8;y<screen.height;y+=16)
            for(int x=8;x<screen.width;x+=16)
            {
                var c=screen.GetPixel(x,y);
                min=Mathf.Min(min,c.grayscale);
                max=Mathf.Max(max,c.grayscale);
                chroma=Mathf.Max(chroma,Mathf.Abs(c.r-c.b));
            }
            if (max-min<.05f || (name.StartsWith("thermal-") ? chroma>.01f : chroma<.015f))
                throw new InvalidOperationException($"Invalid {name} range {min:F3}..{max:F3} chroma {chroma:F3}");
            System.IO.File.WriteAllBytes($"{folder}/{name}.png",screen.EncodeToPNG());
            Record($"Captured {name} {screen.width}x{screen.height}");
        }
        var prefab=Resources.FindObjectsOfTypeAll<ExplosionAudio>().First(x=>!x.gameObject.scene.IsValid() && x.name=="explosion_100kg");
        var building=UnityEngine.Object.FindObjectsByType<MapBuilding>(FindObjectsSortMode.None).OrderBy(x=>(x.transform.position-truck.transform.position).sqrMagnitude).FirstOrDefault();
        GameObject blast=null;
        foreach (var (name,unit,offset,fov) in new (string,Unit,Vector3,float)[] {
            ("summit",null,new Vector3(0,380,-1250),46),
            ("ridge",null,new Vector3(1100,-200,-1600),46),
            ("fleet",ship,new Vector3(600,280,-800),48),
            ("carrier",ship,new Vector3(260,105,-180),36),
            ("ground",truck,new Vector3(14,7,-18),36),
            ("base",truck,new Vector3(320,270,-450),55),
            ("building",truck,new Vector3(65,40,-80),42),
            ("blast",truck,new Vector3(45,28,-85),44),
            ("smoke",truck,new Vector3(45,28,-85),44) })
        {

            if(name=="blast"){
                UnityEngine.Random.InitState(42);
                blast=UnityEngine.Object.Instantiate(prefab.gameObject,truck.transform.position+Vector3.up*3,Quaternion.identity,Datum.origin);
                blast.transform.localScale=Vector3.one*2;
                Record("FX "+blast.name+" "+string.Join(",",blast.GetComponentsInChildren<Renderer>(true).Select(r=>$"{r.name}/{r.gameObject.layer}/{r.sharedMaterial?.name}")));
            }
            for(int i=0;i<(name=="blast"?5:name=="smoke"?55:32);i++)
            {
                foreach(var canvas in CameraCanvases()) canvas.enabled=false;
                var aim = unit ? unit.transform.position+Vector3.up*(unit is Ship ? 14 : 1) : peak;
                if(name=="building" && building) aim=building.transform.position+Vector3.up*5;
                main.transform.SetPositionAndRotation(aim+offset,Quaternion.LookRotation(-offset));
                main.fieldOfView=fov;
                var origin=Datum.originPosition;
                controller.CheckOriginShift();
                peak+=Datum.originPosition-origin;
                if(i%4==0) RenderPipeline.SubmitRenderRequest(main,new RenderPipeline.StandardRequest{destination=visible});
                yield return end;
            }
            Record($"Camera {main.name} mask {main.cullingMask} enabled {main.enabled} near {main.nearClipPlane} far {main.farClipPlane} ortho {main.orthographic} rect {main.rect}");
            RenderPipeline.SubmitRenderRequest(main,new RenderPipeline.StandardRequest{destination=visible});
            RenderTexture.active=visible;
            screen.ReadPixels(new Rect(0,0,screen.width,screen.height),0,0);
            RenderTexture.active=null;
            Save("visible-"+name);
            var mountain = name is "summit" or "ridge" ? screen.GetPixels32() : null;
            AccessTools.Method(plugin,"StartSensor").Invoke(Thermal,new object[]{main});
            var sensor=(Camera)AccessTools.Field(plugin,"sensor").GetValue(Thermal);
            sensor.enabled=false;
            sensor.transform.SetPositionAndRotation(main.transform.position,main.transform.rotation);
            sensor.aspect=main.aspect;
            sensor.fieldOfView=main.fieldOfView;
            var target=sensor.targetTexture;
            var request=new RenderPipeline.StandardRequest{destination=target};
            for(int i=0;i<3;i++) RenderPipeline.SubmitRenderRequest(sensor,request);
            var scaled=RenderTexture.GetTemporary(screen.width,screen.height,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);
            Graphics.Blit(target,scaled);
            RenderTexture.active=scaled;
            screen.ReadPixels(new Rect(0,0,screen.width,screen.height),0,0);
            RenderTexture.active=null;
            RenderTexture.ReleaseTemporary(scaled);
            Save("thermal-"+name);
            if (name is "blast" or "smoke")
            {
                var core=screen.GetPixels(screen.width*45/100,screen.height*55/100,screen.width/10,screen.height/10);
                var mean=core.Average(c=>c.r);
                var hottest=core.Max(c=>c.r);
                Record($"Heat {name} average {mean:F3} peak {hottest:F3}");
                if(mean<.46f || (name=="blast" && hottest<.81f) || (name=="smoke" && mean>.83f))
                    throw new InvalidOperationException($"Unexpected particle heat {name}");
            }
            if (mountain != null)
            {
                var thermal = screen.GetPixels32();
                float snow=0, rock=0;
                int bright=0, dark=0;
                for(int i=0;i<thermal.Length/3;i+=4)
                {
                    if(mountain[i].g>165) { snow+=thermal[i].r; bright++; }
                    if(mountain[i].g<90) { rock+=thermal[i].r; dark++; }
                }
                Record($"{name} snow {snow/bright:F1} rock {rock/dark:F1}");
                if(bright<100 || dark<100 || snow/bright+8>rock/dark)
                    throw new InvalidOperationException("Insufficient snow contrast");
            }
            if (name=="fleet")
            {
                var pass=AccessTools.Field(plugin,"pass").GetValue(Thermal);
                var objects=AccessTools.Field(pass.GetType(),"Objects").GetValue(pass);
                var scale=AccessTools.Method(objects.GetType(),"BoxScale");
                float Size(float d,float z) => (float)scale.Invoke(null,new object[]{d,z});
                var sample=AccessTools.Method(objects.GetType(),"Sample");
                Rect Track()
                {
                    sample.Invoke(objects,new object[]{sensor,null,true,1f});
                    var contacts=(System.Collections.Generic.List<(Unit Unit,Rect Area,float Scale)>)AccessTools.Field(objects.GetType(),"Contacts").GetValue(objects);
                    return contacts.First(c=>c.Unit==ship).Area;
                }
                var first=Track();
                sensor.transform.position+=sensor.transform.right*40;
                var second=Track();
                if(first.center.x<=second.center.x || Size(1000,1)!=1 || Mathf.Abs(Size(5500,1)-.9f)>.001f ||
                    Size(15000,1)!=.8f || Size(15000,1.28f)!=1) throw new InvalidOperationException("Contact tracking or zoom scale");
                Record("PASS immediate reprojection, 100/90/80 percent, zoom reset");
            }
            if(name is "fleet" or "carrier")
            {
                float sum=0, ripple=0;
                int count=0;
                for(int y=32;y<screen.height/2;y+=4)
                for(int x=32;x<screen.width/4;x+=4)
                {
                    float tone=screen.GetPixel(x,y).r;
                    sum+=tone;
                    ripple+=Mathf.Abs(tone-screen.GetPixel(x+4,y).r);
                    count++;
                }
                var mean=sum/count;
                var detail=ripple/count;
                Record($"Water {name} mean {mean:F3} ripple {detail:F4}");
                if(mean<.24f || mean>.42f || detail<.003f || detail>.03f)
                    throw new InvalidOperationException("Water tone or ripple contrast outside expected range");
            }
            AccessTools.Method(plugin,"Close").Invoke(Thermal,null);
        }
        Record("MISSION CHECK PASSED");
        Application.Quit(0);
    }

    private static Canvas[] CameraCanvases() => UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None).Where(c=>c.renderMode!=RenderMode.WorldSpace && c.enabled).ToArray();

    private async UniTask Run()
    {
        Logger.LogInfo("Rendering on " + SystemInfo.graphicsDeviceName);
        var failed = false;
        void Assert(bool pass, string message)
        {
            failed |= !pass;
            Record((pass ? "PASS " : "FAIL ") + message);
        }

        try
        {
            if (Thermal.GetType().GetField("whiteHot", BindingFlags.Instance | BindingFlags.NonPublic) != null) VerifySensor(Assert);
        }
        catch (Exception error)
        {
            Assert(false, error.ToString());
        }
        try
        {
            await VerifyMap(Assert);
        }
        catch (Exception error)
        {
            Assert(false, error.ToString());
        }
        Record(failed ? "UNITY CHECK FAILED" : "UNITY CHECK PASSED");
        Application.Quit(failed ? 1 : 0);
    }

    private void Record(string message)
    {
        Logger.LogInfo(message);
        System.IO.File.AppendAllText("thermal-unity-results.txt", message + Environment.NewLine);
    }

    private void VerifySensor(Action<bool, string> assert)
    {
        var plugin = Thermal.GetType();
        var polarity = AccessTools.Field(plugin, "whiteHot");
        var initial = (bool)polarity.GetValue(Thermal);
        assert(initial, "White Hot is the startup mode");
        polarity.SetValue(Thermal,false);
        var source = new GameObject("Probe").AddComponent<Camera>();
        source.enabled = false;
        source.cullingMask = 1 << 28;
        AccessTools.Method(plugin, "StartSensor").Invoke(Thermal, new object[] { source });
        var camera = (Camera)AccessTools.Field(plugin, "sensor").GetValue(Thermal);
        camera.enabled = false;
        camera.transform.SetPositionAndRotation(new Vector3(0, 10000, 0), Quaternion.identity);
        camera.fieldOfView = 52;
        camera.aspect = 1;
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = Color.white;
        var root = new GameObject("Probe grid");
        var mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        mat.SetColor("_BaseColor", Color.gray);
        for (int i = 0; i < 1024; i++)
        {
            var obj = GameObject.CreatePrimitive(PrimitiveType.Cube);
            obj.layer = 28;
            obj.transform.SetParent(root.transform);
            obj.transform.position = camera.transform.position + new Vector3(i % 32 - 15.5f, i / 32 - 15.5f, 35);
            var renderer = obj.GetComponent<Renderer>();
            renderer.sharedMaterial = mat;
            if (i % 5 == 0) renderer.renderingLayerMask |= 1u << 31;
        }
        Benchmark(camera);
        root.SetActive(false);
        var target = camera.targetTexture;
        assert(target.width == 1024 && target.height == 1024, "1024 square sensor");
        var pixels = new Texture2D(1024,1024,TextureFormat.RGB24,false,true);
        var objects = new GameObject("Material probes");
        void Box(float x, float z, uint bits, float size)
        {
            var obj = GameObject.CreatePrimitive(PrimitiveType.Cube);
            obj.layer = 28;
            obj.transform.SetParent(objects.transform);
            obj.transform.position = camera.transform.position + new Vector3(x,0,z);
            obj.transform.localScale = new Vector3(size,3,.2f);
            var r = obj.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            r.renderingLayerMask = 1 | bits;
        }
        Box(-3,10,0,1.8f);
        Box(-1,10,1u<<29,1.8f);
        Box(1,10,1u<<30,1.8f);
        Box(3,10,1u<<31,1.8f);
        Box(2.4f,8,0,.4f);
        void Draw()
        {
            RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target });
            var old = RenderTexture.active;
            RenderTexture.active = target;
            pixels.ReadPixels(new Rect(0,0,1024,1024),0,0);
            RenderTexture.active = old;
        }
        float Tone(int x) => Mathf.Pow(pixels.GetPixel(x*2,512).r,1f/2.2f);
        Draw();
        System.IO.File.WriteAllBytes("probe.png",pixels.EncodeToPNG());
        var land = Tone(100);
        var building = Tone(204);
        var sea = Tone(308);
        var vehicle = Tone(386);
        var flat = pixels.GetPixels(595,490,40,40);
        assert(flat.Max(c=>c.r)-flat.Min(c=>c.r) <= 1f/255, "flat water material has no added pattern");
        assert(Mathf.Abs(land-building)<.055f && building>=land-.01f && sea<.82f && sea>vehicle+.09f && building>vehicle+.09f && vehicle>.32f && vehicle<.60f,
            $"land {land:F3} structure {building:F3} water {sea:F3} vehicle {vehicle:F3}");
        assert(Mathf.Abs(Tone(414) - land) < .03f && Tone(414) > vehicle + .09f, $"foreground occludes vehicle {Tone(414):F3}");
        Box(-2.4f,8,1u<<31,.8f);
        var cutout = objects.transform.GetChild(objects.transform.childCount-1).GetComponent<Renderer>();
        var clipped = new Material(mat) { renderQueue = 2450 };
        clipped.EnableKeyword("_ALPHATEST_ON");
        clipped.SetFloat("_AlphaClip",1);
        clipped.SetColor("_BaseColor",Color.clear);
        cutout.sharedMaterial = clipped;
        Draw();
        assert(Mathf.Abs(Tone(100)-land)<.03f, $"cutout leaves no solid plate {Tone(100):F3}");
        cutout.gameObject.SetActive(false);
        UnityEngine.Object.Destroy(clipped);
        var texture = new Texture2D(2, 1, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point };
        texture.SetPixels(new[] { Color.black, Color.white });
        texture.Apply();
        mat.EnableKeyword("_EMISSION");
        mat.SetColor("_EmissionColor",Color.white);
        mat.SetTexture("_EmissionMap",texture);
        Draw();
        var left = Tone(386);
        var right = Tone(444);
        assert(Mathf.Abs(left-right) > .05f && Mathf.Max(left,right) < .62f,
            $"vehicle retains texture inside dark range {left:F3}/{right:F3}");
        mat.DisableKeyword("_EMISSION");
        mat.SetColor("_EmissionColor",Color.black);
        UnityEngine.Object.Destroy(texture);

        polarity.SetValue(Thermal,true);
        Draw();
        assert(Mathf.Abs(Tone(386)-(1-vehicle))<.03f && Mathf.Abs(Tone(100)+land-1)<.03f,"White Hot inversion");
        polarity.SetValue(Thermal,false);
        var pass = AccessTools.Field(plugin, "pass").GetValue(Thermal);
        var last = AccessTools.Field(pass.GetType(), "last");
        camera.backgroundColor = Color.black;
        for (int i = 0; i < 10; i++)
        {
            last.SetValue(pass, Time.unscaledTime - .2f);
            Draw();
        }
        var bright = Tone(100);
        camera.backgroundColor = Color.white;
        last.SetValue(pass, Time.unscaledTime - .05f);
        Draw();
        var middle = Tone(100);
        for (int i = 0; i < 6; i++)
        {
            last.SetValue(pass, Time.unscaledTime - .2f);
            Draw();
        }
        assert(bright > middle && middle > Tone(100), $"GPU adaptation {bright:F3} > {middle:F3} > {Tone(100):F3}");
        objects.SetActive(false);
        UnityEngine.Object.Destroy(objects);
        UnityEngine.Object.Destroy(root);
        UnityEngine.Object.Destroy(mat);
        polarity.SetValue(Thermal,initial);
        AccessTools.Method(plugin, "Close").Invoke(Thermal, null);
    }

    private async UniTask VerifyMap(Action<bool, string> assert)
    {
        await UniTask.Delay(3500, ignoreTimeScale: true);
        var loader = Resources.FindObjectsOfTypeAll<MapLoader>().First();
        Record("Unity " + Application.unityVersion);
        var config = NewMissionConfig.DefaultMission();
        config.Map = MapKey.GameWorldPrefab("Terrain1");
        Record("Loading stock map " + "Terrain1");
        await loader.Load(config.Map);
        await UniTask.Delay(1500, ignoreTimeScale: true);
        var level = NetworkSceneSingleton<LevelInfo>.i;
        if (!level)
            throw new InvalidOperationException("No LevelInfo on loaded map");
        var sea = Datum.LocalSeaY;
        bool Ground(float x, float z, out Vector3 point)
        {
            if (Physics.Raycast(new Vector3(x, sea + 6000f, z), Vector3.down, out var hit, 6010f, PhysicsLayers.StaticsMask) && hit.point.y > sea + 8f)
            {
                point = hit.point;
                return true;
            }
            point = new Vector3(x, sea, z);
            return false;
        }
        Vector3 land = default, water = default;
        var found = false;
        for (var z = -16000; z < 16000 && !found; z += 400)
        for (var x = -16000; x < 16000 && !found; x += 400)
            found = Ground(x, z, out land) && !Ground(x + 400f, z, out water) && !Ground(x + 800f, z, out _);
        if (!found)
            throw new InvalidOperationException("Could not locate coast with the game terrain collider");
        var point = (land + water) * 0.5f + Vector3.up * 900f;
        var source = new GameObject("Map test camera").AddComponent<Camera>();
        source.enabled = false;
        source.transform.SetPositionAndRotation(point, Quaternion.Euler(88f, 0f, 0f));
        var cullDistances = source.layerCullDistances;
        cullDistances[30] = 1500f;
        source.layerCullDistances = cullDistances;
        var pluginType = Thermal.GetType();
        AccessTools.Method(pluginType, "StartSensor").Invoke(Thermal, new object[] { source });
        var camera = (Camera)AccessTools.Field(pluginType, "sensor").GetValue(Thermal);
        camera.enabled = false;
        camera.transform.SetPositionAndRotation(point, source.transform.rotation);
        var toggleDetail = AccessTools.Method(pluginType, "ToggleDetail");
        assert((string)AccessTools.Property(pluginType, "ModeLabel").GetValue(Thermal) == "LONG",
            "the thermal camera starts in LONG");
        toggleDetail.Invoke(Thermal, null);
        var settings = AccessTools.Field(pluginType, "settings").GetValue(Thermal);
        var lod = (BepInEx.Configuration.ConfigEntry<float>)AccessTools.Field(settings.GetType(), "Lod").GetValue(settings);
        assert(Mathf.Approximately(camera.layerCullDistances[30], 3000f * lod.Value) &&
            Mathf.Approximately(source.layerCullDistances[30], 1500f), "DETAIL preserves the extended camera limits");
        assert(camera.layerCullDistances[PhysicsLayers.Ships] == 42000f && camera.useOcclusionCulling,
            "DETAIL keeps the 42 km ship limit and enables stock occlusion culling");
        var tree = UnityEngine.Object.FindFirstObjectByType<NuclearOption.Effects.TreeRenderer>();
        if (tree)
        {
            var original = tree.TreeRangeMultiplier;
            var args = new object[] { tree, 0f };
            AccessTools.Method(pluginType, "ExtendTreeRange").Invoke(null, args);
            assert(tree.TreeRangeMultiplier >= NuclearOption.Effects.DetailSettings.TreeRangeMultiplierMax,
                "extended detail uses the maximum stock tree radius on Terrain1");
            AccessTools.Method(pluginType, "RestoreTreeRange").Invoke(null, args);
            assert(Mathf.Approximately(tree.TreeRangeMultiplier, original), "stock tree setting is restored after culling");
        }
        else
            assert(false, "Terrain1 must have a stock tree renderer");
        var originalFog = RenderSettings.fog;
        RenderSettings.fog = true;
        var beginCamera = AccessTools.Method(pluginType, "BeginCamera");
        var endCamera = AccessTools.Method(pluginType, "EndCamera");
        var cameraArgs = new object[] { default(ScriptableRenderContext), camera };
        beginCamera.Invoke(Thermal, cameraArgs);
        assert(!RenderSettings.fog, "DETAIL disables fog for the thermal camera");
        endCamera.Invoke(Thermal, cameraArgs);
        assert(RenderSettings.fog, "DETAIL restores scene fog after rendering");
        toggleDetail.Invoke(Thermal, null);
        assert(camera.farClipPlane >= 200000f && camera.layerCullDistances[30] == 0f &&
            camera.layerCullDistances[PhysicsLayers.Ships] == 0f &&
            (string)AccessTools.Property(pluginType, "ModeLabel").GetValue(Thermal) == "LONG",
            "LONG draws at least 200 km without per-layer camera limits");
        beginCamera.Invoke(Thermal, cameraArgs);
        assert(!RenderSettings.fog, "LONG disables fog for the thermal camera");
        endCamera.Invoke(Thermal, cameraArgs);
        assert(RenderSettings.fog, "LONG restores scene fog after rendering");
        RenderSettings.fog = originalFog;
        toggleDetail.Invoke(Thermal, null);
        assert((string)AccessTools.Property(pluginType, "ModeLabel").GetValue(Thermal) == "DETAIL" &&
            camera.layerCullDistances[PhysicsLayers.Ships] == 42000f, "F8 cycles from LONG directly to DETAIL");
        var fullscreenFlag = AccessTools.Field(pluginType, "fullscreen");
        fullscreenFlag.SetValue(Thermal, true);
        var renderer = UnityEngine.Object.FindFirstObjectByType<NuclearOption.Effects.DetailRenderer>();
        if (renderer)
        {
            var slot = AccessTools.Field(renderer.GetType(), "camera");
            var original = slot.GetValue(renderer);
            var args = new object[] { renderer, null };
            camera.enabled = true;
            AccessTools.Method(pluginType, "UseSensorDetailCamera").Invoke(null, args);
            camera.enabled = false;
            assert(ReferenceEquals(slot.GetValue(renderer), camera), "fullscreen trees use the actual thermal camera frustum");
            AccessTools.Method(pluginType, "RestoreDetailCamera").Invoke(null, args);
            assert(ReferenceEquals(slot.GetValue(renderer), original), "stock detail camera is restored");
        }
        fullscreenFlag.SetValue(Thermal, false);
        var target = camera.targetTexture;
        camera.aspect = 1;
        var pixels = new Texture2D(target.width, target.height, TextureFormat.RGB24, false, true);
        var raw = new Texture2D(target.width, target.height, TextureFormat.RGBAHalf, false, true);
        void Capture(string name)
        {
            source.CopyFrom(camera);
            source.transform.SetPositionAndRotation(camera.transform.position, camera.transform.rotation);
            foreach (var view in new[] { source, camera })
            {
                RenderPipeline.SubmitRenderRequest(view, new RenderPipeline.StandardRequest { destination = target });
                var previous = RenderTexture.active;
                RenderTexture.active = target;
                raw.ReadPixels(new Rect(0,0,target.width,target.height),0,0);
                RenderTexture.active = previous;
                var samples = raw.GetPixels();
                for (int i = 0; i < samples.Length; i++) samples[i] = samples[i].gamma;
                pixels.SetPixels(samples);
                System.IO.File.WriteAllBytes((view == camera ? "thermal-" : "visible-")+name+".png", pixels.EncodeToPNG());
            }
        }
        Capture("coast");
        float Average(Vector3 world)
        {
            var uv = camera.WorldToViewportPoint(world);
            var x = Mathf.Clamp((int)(uv.x * pixels.width), 5, pixels.width - 6);
            var y = Mathf.Clamp((int)(uv.y * pixels.height), 5, pixels.height - 6);
            return pixels.GetPixels(x - 5, y - 5, 11, 11).Average(c => c.grayscale);
        }
        var landTone = Average(land);
        var waterTone = Average(water);
        assert(landTone < .45f && waterTone > .22f && waterTone < .42f,
            $"stock coast water {waterTone:F3} and terrain {landTone:F3}, {land} / {water}");
        var low = water + new Vector3(900f, 88f, 0f);
        for (var i = 0; i < 10 && Ground(low.x, low.z, out _); i++)
            low.x += 400f;
        if (Ground(low.x, low.z, out _))
            throw new InvalidOperationException("Low camera is not above water");
        var aimPoint = new Vector3(point.x, sea + 40f, water.z);
        camera.transform.SetPositionAndRotation(low, Quaternion.LookRotation(aimPoint - low));
        Capture("coast-low");
        var lowWater = Average(water);
        var lowGround = Average(land);
        var waterSamples = pixels.GetPixels(320,48,640,152);
        var spread = waterSamples.Max(c=>c.r)-waterSamples.Min(c=>c.r);
        assert(spread > .003f && spread < .2f, $"water tonal range at 88 m {spread:F4}");
        assert(lowGround < .45f && lowWater > .22f && lowWater < .42f,
            $"stock coast at 88 m water {lowWater:F3} and terrain {lowGround:F3}");
        var farCamera = new Vector3(low.x, sea + 182f, low.z);
        var heading = Enumerable.Range(0, 24).Select(i => Quaternion.Euler(0f, i * 15f, 0f) * Vector3.forward)
            .OrderByDescending(direction => Enumerable.Range(1, 8).Count(step =>
            {
                var sample = farCamera + direction * (step * 3000f);
                return !Ground(sample.x, sample.z, out _);
            })).First();
        camera.transform.SetPositionAndRotation(farCamera, Quaternion.LookRotation(heading + Vector3.down * Mathf.Tan(4.5f * Mathf.Deg2Rad)));
        Capture("horizon");
        toggleDetail.Invoke(Thermal, null);
        fullscreenFlag.SetValue(Thermal,true);
        if (target.width != 1024 || target.height != 1024)
            camera.targetTexture = new RenderTexture(1024,1024,24,RenderTextureFormat.ARGB32);
        camera.aspect = 16f/9;
        Record("Terrain1 LONG fullscreen horizon");
        Benchmark(camera);
        fullscreenFlag.SetValue(Thermal,false);
        var horizon = camera.WorldToViewportPoint(farCamera + heading * 10000f).y;
        var top = Mathf.FloorToInt(horizon * pixels.height);
        var peak = 0f;
        for (var y = top - 28; y < top - 1; y++)
        {
            var row = pixels.GetPixels(pixels.width / 3, y, pixels.width / 3, 1).Average(c => c.grayscale);
            peak = Mathf.Max(peak, row);
        }
        assert(peak < 0.85f, $"open-water horizon at 182 m stays gray, peak row luminance {peak:F3}");
        camera.aspect = 1;
        var mfd = AccessTools.Field(pluginType,"mfd").GetValue(Thermal);
        var mfdType = mfd.GetType();
        var drone = Resources.FindObjectsOfTypeAll<Aircraft>().FirstOrDefault(ac => !ac.GetComponentInChildren<Cockpit>(true));
        var attached = drone ? (bool)AccessTools.Method(mfdType,"Attach").Invoke(mfd,new object[]{drone,1,0}) :
            (bool)AccessTools.Method(mfdType,"FloatPanel").Invoke(mfd,null);
        assert(attached && (bool)AccessTools.Property(mfdType,"Visible").GetValue(mfd), $"fallback display opens {drone?.name}");
        AccessTools.Method(mfdType,"Close").Invoke(mfd,null);
        assert(!(bool)AccessTools.Property(mfdType,"Active").GetValue(mfd),"fallback display closes");
        var peakPoint = land;
        for (int z = -48000; z <= 48000; z += 800)
        for (int x = -48000; x <= 48000; x += 800)
            if (Ground(x,z,out var hit) && hit.y > peakPoint.y) peakPoint = hit;
        Record($"Summit {peakPoint}");
        camera.aspect = 1;
        camera.fieldOfView = 48;
        camera.transform.position = peakPoint + new Vector3(0,800,-1400);
        camera.transform.LookAt(peakPoint);
        Capture("summit");
        float Band(int y) => pixels.GetPixels(320,y,384,100).Average(c => c.r);
        var snow = Band(220);
        var rock = Band(670);
        assert(snow + .045f < rock, $"Terrain1 summit snow {snow:F3} cooler than exposed rock {rock:F3}");
        camera.aspect = 16f/9;
        var pad = land;
        float slope = float.MaxValue;
        for (int i = 0; i < 900 && slope > .06f; i++)
        {
            if (!Ground(-15000+1000*(i%30), -15000+1000*(i/30),out var candidate)) continue;
            var diff = 0f;
            foreach (var direction in new[]{Vector3.left,Vector3.right,Vector3.forward,Vector3.back})
            {
                var q = candidate + 12*direction;
                diff = Ground(q.x,q.z,out var h) ? Mathf.Max(diff, Mathf.Abs(candidate.y-h.y)) : float.MaxValue;
            }
            if (diff < slope) { pad = candidate; slope = diff; }
        }
        Record($"Ground test elevation difference {slope:F2} m over 12 m");
        var models = Resources.FindObjectsOfTypeAll<Unit>();
        var objects = AccessTools.Field(AccessTools.Field(pluginType,"pass").FieldType, "Objects").GetValue(AccessTools.Field(pluginType,"pass").GetValue(Thermal));
        var mark = AccessTools.Method(objects.GetType(),"Mark");
        foreach (var (name,range,angle) in new[] { ("Destroyer1",320f,65f), ("Frigate1",260f,55f),
            ("Fighter1",34f,35f), ("Multirole1",38f,50f), ("MBT1",18f,52f), ("AFV8_IFV",18f,40f) })
        {
            var unit = models.First(x => x.name == name);
            var model = new GameObject(name);
            var ground = unit is GroundVehicle;
            var center = ground ? pad + Vector3.up*.5f : farCamera + heading * 320f + Vector3.down * (unit is Ship ? 182f : 20f);
            model.transform.position = center;
            model.transform.rotation = Quaternion.LookRotation(Quaternion.AngleAxis(angle, Vector3.up) * heading);
            foreach (var original in unit.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (original.name.IndexOf("LOD", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    original.name.Contains("ladder") || original.name.Contains("chocks") ||
                    !original.TryGetComponent<MeshFilter>(out var filter) || !filter.sharedMesh) continue;
                var part = new GameObject(original.name);
                part.transform.SetParent(model.transform,false);
                part.transform.localPosition = unit.transform.InverseTransformPoint(original.transform.position);
                part.transform.localRotation = Quaternion.Inverse(unit.transform.rotation) * original.transform.rotation;
                part.transform.localScale = original.transform.lossyScale;
                part.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
                part.AddComponent<MeshRenderer>().sharedMaterials = original.sharedMaterials;
            }
            if (ground)
            {
                var bottom = model.GetComponentsInChildren<MeshRenderer>().Min(r => r.bounds.min.y);
                model.transform.position += Vector3.up*(pad.y-bottom);
            }
            mark.Invoke(objects,new object[]{model.transform,1u<<31});
            camera.transform.position = center - heading*range + Vector3.up*range*.56f;
            camera.transform.LookAt(center + Vector3.up * (ground ? 1 : unit is Ship ? 10 : 0));
            camera.fieldOfView = 32;
            Capture(name);
            var sample = pixels.GetPixels();
            var hot = sample.Count(c=>c.r>.43f);
            var peakHeat = sample.Max(c=>c.r);
            if(unit is Aircraft)
            {
                var core=sample.Count(c=>c.r>.73f);
                assert(core>80 && core<hot*.45f,$"{name} localized nozzle heat {core}/{hot}");
            }
            assert(hot>1000 && hot<sample.Length*.55f, $"{name} warm pixels {hot} peak {peakHeat:F3}");
            if (name == "Fighter1" || name == "Destroyer1")
            {
                camera.fieldOfView = 65;
                camera.transform.position = center - heading*range*2 + Vector3.up*range*.37f;
                camera.transform.LookAt(center);
                Capture(name+"-wide");
                var distant = pixels.GetPixels().Count(c=>c.r>.43f);
                assert(distant>100 && distant<hot/2,$"{name} wide field warm pixels {distant}");
            }
            model.SetActive(false);
            UnityEngine.Object.Destroy(model);
        }
        UnityEngine.Object.Destroy(raw);
        UnityEngine.Object.Destroy(pixels);
        AccessTools.Method(pluginType, "Close").Invoke(Thermal, null);
    }
}
