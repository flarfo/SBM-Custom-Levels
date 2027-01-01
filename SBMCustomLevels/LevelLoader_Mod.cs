using BepInEx;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Collections.Generic;
using SBM_CustomLevels.Editor;
using SBM_CustomLevels.Objects;

namespace SBM_CustomLevels
{
    [BepInPlugin("flarfo.sbm.customlevels", "SBM_CustomLevels", "1.5.0")]
    public class LevelLoader_Mod : BaseUnityPlugin
    {
        private readonly string pluginName = "SBM_LevelLoader";

        public static string levelsPath = Path.Combine(Path.GetDirectoryName(Application.dataPath), "levels");
        public static string deathmatchPath = Path.Combine(levelsPath, "Deathmatch");
        public static string basketballPath = Path.Combine(levelsPath, "Basketball");
        public static string carrotGrabPath = Path.Combine(levelsPath, "Carrot Grab");

        public static List<World> worldsList = new List<World>();

        public static readonly int maxLevels = 10;
        public static readonly int maxWorlds = 16;

        public static Material skyboxWorld1;
        public static Material skyboxWorld2;
        public static Material skyboxWorld3;
        public static Material skyboxWorld4;
        public static Material skyboxWorld5;

        //initialize plugin and start harmony
        private void Awake()
        {
            Harmony harmony = new Harmony(pluginName);

            harmony.PatchAll();

            // The physics backend starts after plugins load on Unity 6; touching it from Awake crashes the game.
            SceneManager.sceneLoaded += (scene, mode) => Physics.IgnoreLayerCollision(5, 0); // UI layer for no collision

            Logger.LogInfo($"Plugin {pluginName} is loaded!");

            if (!Directory.Exists(levelsPath))
            {
                Directory.CreateDirectory(levelsPath);
            }

            if (!Directory.Exists(basketballPath))
            {
                Directory.CreateDirectory(basketballPath);
            }

            if (!Directory.Exists(deathmatchPath))
            {
                Directory.CreateDirectory(deathmatchPath);
            }

            if (!Directory.Exists(carrotGrabPath))
            {
                Directory.CreateDirectory(carrotGrabPath);
            }

            UpdateWorldsList();

            GameObject levelManager = new GameObject("LevelManager", typeof(LevelManager));
            levelManager.hideFlags = HideFlags.HideAndDontSave;

            GameObject editorManager = new GameObject("LevelEditor", typeof(EditorManager));
            editorManager.hideFlags = HideFlags.HideAndDontSave;

            GameObject menuManager = new GameObject("MenuManager", typeof(MenuManager));
            menuManager.hideFlags = HideFlags.HideAndDontSave;

            GameObject guestCompatibility = new GameObject("GuestCompatibility", typeof(GuestCompatibility));
            guestCompatibility.hideFlags = HideFlags.HideAndDontSave;

            // Plugins load before the engine has finished starting on Unity 6, and setting up Standard shader
            // materials that early crashes the game. Wait for the first scene.
            SceneManager.sceneLoaded += LoadBundleAssets;
        }

        private void LoadBundleAssets(Scene scene, LoadSceneMode mode)
        {
            SceneManager.sceneLoaded -= LoadBundleAssets;

            Shader standardShader = Shader.Find("Standard");
            bool exists = standardShader != null && standardShader.isSupported;

            Debug.Log($"Standard shader exists and is supported: {exists}");

            Logger.LogInfo("Loading sbm-bundle assets...");

            AssetBundle sbmBundle = GetAssetBundleFromResources("sbm-bundle");

            skyboxWorld1 = sbmBundle.LoadAsset<Material>("Skybox_World1");
            skyboxWorld2 = sbmBundle.LoadAsset<Material>("Skybox_World2");
            skyboxWorld3 = sbmBundle.LoadAsset<Material>("Skybox_World3");
            skyboxWorld4 = sbmBundle.LoadAsset<Material>("Skybox_World4");
            skyboxWorld5 = sbmBundle.LoadAsset<Material>("Skybox_World5");

            EditorManager.fakeWater = sbmBundle.LoadAsset<GameObject>("Water_W4");
            EditorManager.fakeWater.AddComponent<WaterDataContainer>();

            EditorManager.iceSledSpikesGuide = sbmBundle.LoadAsset<GameObject>("IceSledSpikesGuide");
            EditorManager.playerSpawn = sbmBundle.LoadAsset<GameObject>("PlayerSpawn");

            EditorManager.scaffoldingBlock = sbmBundle.LoadAsset<GameObject>("ScaffoldingBlock");
            EditorManager.scaffoldingCorner = sbmBundle.LoadAsset<GameObject>("ScaffoldingCorner");
            EditorManager.scaffoldPanelBlack = sbmBundle.LoadAsset<GameObject>("ScaffoldPanelBlack");
            EditorManager.scaffoldPanelBrown = sbmBundle.LoadAsset<GameObject>("ScaffoldPanelBrown");

            EditorManager.outlineMask = sbmBundle.LoadAsset<Material>("OutlineMask");
            EditorManager.outlineFill = sbmBundle.LoadAsset<Material>("OutlineFill");

            EditorManager.colorBlock = sbmBundle.LoadAsset<GameObject>("ColorBlock");
            EditorManager.colorBlockCorner = sbmBundle.LoadAsset<GameObject>("ColorBlockCorner");
            EditorManager.colorBlock.AddComponent<ColorData>();
            EditorManager.colorBlockCorner.AddComponent<ColorData>();

            MinecartRailHelper.railSplineTile = sbmBundle.LoadAsset<Mesh>("RailSplineTile");
            MinecartRailHelper.railMaterial = sbmBundle.LoadAsset<Material>("MinecartRail");
            MinecartRailHelper.railNodeHandle = sbmBundle.LoadAsset<GameObject>("RailNode");

            SplineMakerHelper.splineNodeHandle = sbmBundle.LoadAsset<GameObject>("RailNode");
            SplineMakerHelper.splineMaterial = sbmBundle.LoadAsset<Material>("ScaffoldPlatform");

            sbmBundle.Unload(false);

            // Must happen before anything is instantiated from these assets.
            UseGameStandardShader(standardShader,
                new[] { EditorManager.fakeWater, EditorManager.iceSledSpikesGuide, EditorManager.playerSpawn,
                    EditorManager.scaffoldingBlock, EditorManager.scaffoldingCorner, EditorManager.scaffoldPanelBlack,
                    EditorManager.scaffoldPanelBrown, EditorManager.colorBlock, EditorManager.colorBlockCorner,
                    MinecartRailHelper.railNodeHandle },
                new[] { MinecartRailHelper.railMaterial, SplineMakerHelper.splineMaterial });

            EditorManager.playerSpawn.layer = 5; // UI layer for no collision
            MinecartRailHelper.railNodeHandle.layer = 5; // UI layer for no collision
            SplineMakerHelper.splineNodeHandle.layer = 5; // UI layer for no collision

            Logger.LogInfo("Assets loaded.");
        }
        
        /// <summary>
        /// Points bundled materials that use the Standard shader at the game's own copy of it.
        /// </summary>
        private static void UseGameStandardShader(Shader standardShader, GameObject[] prefabs, Material[] materials)
        {
            var allMaterials = prefabs
                .SelectMany(prefab => prefab.GetComponentsInChildren<Renderer>(true))
                .SelectMany(renderer => renderer.sharedMaterials)
                .Concat(materials)
                .Where(material => material != null)
                .Distinct();

            foreach (Material material in allMaterials)
            {
                // A shader that isn't in the bundle or the game shows up as Unity's error shader.
                string shaderName = material.shader != null ? material.shader.name : null;

                if (shaderName != null && shaderName != "Standard" && shaderName != "Hidden/InternalErrorShader")
                {
                    continue;
                }

                int renderQueue = material.rawRenderQueue;
                material.shader = standardShader;
                material.renderQueue = renderQueue;

                Debug.Log($"Replaced shader on material {material.name} (was {shaderName ?? "missing"})");
            }
        }

        public static void UpdateWorldsList()
        {
            worldsList.Clear();

            int count = 0;

            List<World> tempWorlds = new List<World>();

            // order by creation time, a bad partial fix for alphabetical not being consistent when new worlds added
            foreach (string worldPath in Directory.GetDirectories(levelsPath).OrderBy(p => new DirectoryInfo(p).CreationTime))
            {
                if (count == maxWorlds)
                {
                    break;
                }
                
                string worldName = new DirectoryInfo(worldPath).Name;

                if (worldName == "Deathmatch" || worldName == "Basketball" || worldName == "Carrot Grab")
                {
                    tempWorlds.Add(new World(worldName));
                    count++;
                    continue;
                }

                worldsList.Add(new World(worldName));

                count++;
            }

            // make sure party levels are always at the end
            worldsList.AddRange(tempWorlds);
        }

        /// <summary>
        /// Returns AssetBundle from embedded resources based on the given filename.
        /// </summary>
        /// <param name="fileName"></param>
        /// <returns></returns>
        public static AssetBundle GetAssetBundleFromResources(string fileName)
        {
            var execAssembly = Assembly.GetExecutingAssembly();

            var resourceName = execAssembly.GetManifestResourceNames()
                .Single(str => str.EndsWith(fileName));

            // LoadFromStream reads the stream again on every LoadAsset, so it can't be closed here.
            // Loading from memory avoids having to keep a stream alive alongside the bundle.
            using (var stream = execAssembly.GetManifestResourceStream(resourceName))
            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                return AssetBundle.LoadFromMemory(buffer.ToArray());
            }
        }

        /// <summary>
        /// Returns AssetBundle from file location (bundle must be located in same folder as plugin).
        /// </summary>
        /// <param name="bundleName"></param>
        /// <returns></returns>
        public static AssetBundle GetAssetBundleFromFile(string bundleName)
        {
            string path = Path.Combine(Directory.GetParent(Assembly.GetExecutingAssembly().Location).ToString(), bundleName);

            AssetBundle bundle = null;

            try
            {
                bundle = AssetBundle.LoadFromFile(path);
            }
            catch
            {
                Debug.LogError("Loading AssetBundle from file failed!");
            }

            return bundle;
        }
    }

    public sealed class World
    {
        public List<Level> levels = new List<Level>();
        public string worldPath;

        public string Name { get; private set; }

        // the party level folders hold any number of unrelated levels rather than a numbered series
        private bool IsParty
        {
            get { return Name == "Deathmatch" || Name == "Basketball" || Name == "Carrot Grab"; }
        }

        public World(string name)
        {
            Name = name;
            worldPath = Path.Combine(LevelLoader_Mod.levelsPath, name);
            UpdateLevels();
        }

        public void UpdateLevels()
        {
            levels.Clear();

            if (Directory.Exists(worldPath))
            {
                IEnumerable<string> files = Directory.GetFiles(worldPath, "*.sbm");

                // new party levels go last, whatever the others are called
                if (IsParty)
                {
                    files = files.OrderBy(file => File.GetCreationTimeUtc(file));
                }
                else // by number, since alphabetically 10 comes before 2
                {
                    files = files.OrderBy(file => ulong.TryParse(Path.GetFileNameWithoutExtension(file), out ulong number) ? number : ulong.MaxValue);
                }

                foreach (var dir in files)
                {
                    string fileName = Path.GetFileNameWithoutExtension(dir);

                    // party levels can be called anything
                    if (IsParty || ulong.TryParse(fileName, out _))
                    {
                        levels.Add(new Level(dir));
                    }
                }
            }
        }
    }

    public sealed class Level
    {
        public string levelPath;

        public Level(string _levelPath)
        {
            levelPath = _levelPath;
        }
    }
}
