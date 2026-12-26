using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Profiling;

namespace TenMillionPixelsLowMem
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class LowMemPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.custom.tenmillionpixels.lowmem";
        public const string PluginName = "10 Million Pixels LowMem";
        public const string PluginVersion = "1.2.2";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> DisableUnusedChunks;
        internal static ConfigEntry<bool> SkipMenuWorldAlloc;
        internal static ConfigEntry<bool> ReuseWorldTilesArray;
        internal static ConfigEntry<bool> SkipUnreachableOuterBlocks;
        internal static ConfigEntry<bool> TrimOuterPagesFromWorkingSet;
        internal static ConfigEntry<bool> OptimizeRenderTexture;
        internal static ConfigEntry<bool> OptimizeTreasureMask;
        internal static ConfigEntry<bool> UnloadTreasureTextureAfterMask;
        internal static ConfigEntry<bool> RunGcAfterStartup;

        private Harmony _harmony;
        private WorldManager _trackedWorld;
        private bool _loggedWorldGenDone;

        private void Awake()
        {
            Log = Logger;

            DisableUnusedChunks = Config.Bind(
                "Memory",
                "DisableUnusedChunks",
                true,
                "Skip allocating legacy physicsChunks (when BallSimulator.UseGrid is active) and visualChunks (when ComputeShader rendering is active).");

            SkipMenuWorldAlloc = Config.Bind(
                "Memory",
                "SkipMenuWorldAlloc",
                true,
                "Skip allocating worldTiles, RenderTexture, and treasure mask on the title screen before a save slot is selected.");

            ReuseWorldTilesArray = Config.Bind(
                "Memory",
                "ReuseWorldTilesArray",
                true,
                "Reuse the same worldTiles[,] array across scene reloads / save slot switches so Mono never allocates two 1.47 GB arrays at once.");

            SkipUnreachableOuterBlocks = Config.Bind(
                "Memory",
                "SkipUnreachableOuterBlocks",
                true,
                "Skip background generation of completely unreachable outer-wall blocks (outside playable area + 1-block margin).");

            TrimOuterPagesFromWorkingSet = Config.Bind(
                "Memory",
                "TrimOuterPagesFromWorkingSet",
                true,
                "Use Windows VirtualAlloc(MEM_RESET) + VirtualUnlock on strictly zero-filled unreachable outer pages of worldTiles[,] to evict ~1 GB from physical RAM (Working Set).");

            OptimizeRenderTexture = Config.Bind(
                "Memory",
                "OptimizeRenderTexture",
                true,
                "Remove unused 16-bit depth buffer from the 6400x6400 world RenderTexture and properly Release() it on scene unload.");

            OptimizeTreasureMask = Config.Bind(
                "Memory",
                "OptimizeTreasureMask",
                true,
                "Read treasure Texture2D in 64-row strips instead of allocating a full-image Color[] array, and skip unused treasureRedSteps when procedural colors are enabled.");

            UnloadTreasureTextureAfterMask = Config.Bind(
                "Memory",
                "UnloadTreasureTextureAfterMask",
                true,
                "Unload the 5024x5024 readable treasure Texture2D (~72 MB) after BuildTreasureMask finishes copying its flags.");

            RunGcAfterStartup = Config.Bind(
                "Memory",
                "RunGcAfterStartup",
                true,
                "Trigger garbage collection after treasure mask building and after background world generation finishes.");

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll(typeof(WorldMemoryPatches));
            _harmony.PatchAll(typeof(ComputeTexturePatches));
            _harmony.PatchAll(typeof(ChunkManagerGuardPatches));

            PatchWorldStartNewArray();

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded.");
        }

        private void PatchWorldStartNewArray()
        {
            try
            {
                Type wmType = typeof(WorldManager);
                Type stateMachine = wmType.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
                    .FirstOrDefault(t => t.Name.Contains("<Start>d__"));

                if (stateMachine == null)
                {
                    Log.LogWarning("Could not find WorldManager.<Start>d__ state machine for worldTiles reuse patch.");
                    return;
                }

                MethodInfo moveNext = stateMachine.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                MethodInfo transpiler = typeof(WorldMemoryPatches).GetMethod(nameof(WorldMemoryPatches.ReuseWorldTilesTranspiler), BindingFlags.Static | BindingFlags.NonPublic);
                _harmony.Patch(moveNext, transpiler: new HarmonyMethod(transpiler));
                Log.LogInfo($"Patched {stateMachine.Name}.MoveNext for worldTiles reuse.");
            }
            catch (Exception ex)
            {
                Log.LogWarning($"Failed to patch WorldManager.Start state machine: {ex.Message}");
            }
        }

        private void Update()
        {
            WorldManager wm = WorldManager.Instance;
            if (wm != _trackedWorld)
            {
                _trackedWorld = wm;
                _loggedWorldGenDone = false;
                WorldMemoryPatches.ResetState();
            }

            if (wm != null && wm.worldGenerationDone && !_loggedWorldGenDone)
            {
                _loggedWorldGenDone = true;

                if (RunGcAfterStartup.Value)
                {
                    RunGc("world generation complete");
                }

                if (SkipUnreachableOuterBlocks.Value && TrimOuterPagesFromWorkingSet.Value)
                {
                    WorldMemoryPatches.TrimUnusedWorldTilePages(wm);
                }

                LogMemoryUsage("final after trim");
                LogTopNativeAssets();
            }
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }

        internal static void RunGc(string reason)
        {
            try
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                LogMemoryUsage($"after GC ({reason})");
            }
            catch (Exception ex)
            {
                Log.LogWarning($"GC failed ({reason}): {ex.Message}");
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_MEMORY_COUNTERS_EX
        {
            public uint cb;
            public uint PageFaultCount;
            public UIntPtr PeakWorkingSetSize;
            public UIntPtr WorkingSetSize;
            public UIntPtr QuotaPeakPagedPoolUsage;
            public UIntPtr QuotaPagedPoolUsage;
            public UIntPtr QuotaPeakNonPagedPoolUsage;
            public UIntPtr QuotaNonPagedPoolUsage;
            public UIntPtr PagefileUsage;
            public UIntPtr PeakPagefileUsage;
            public UIntPtr PrivateUsage;
        }

        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool GetProcessMemoryInfo(IntPtr hProcess, out PROCESS_MEMORY_COUNTERS_EX counters, uint size);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        internal static void LogMemoryUsage(string label)
        {
            try
            {
                long monoUsedMb = Profiler.GetMonoUsedSizeLong() / (1024 * 1024);
                long monoHeapMb = Profiler.GetMonoHeapSizeLong() / (1024 * 1024);
                long unityAllocMb = Profiler.GetTotalAllocatedMemoryLong() / (1024 * 1024);
                long unityResMb = Profiler.GetTotalReservedMemoryLong() / (1024 * 1024);

                long wsMb = -1;
                long privMb = -1;
                if (GetProcessMemoryInfo(GetCurrentProcess(), out PROCESS_MEMORY_COUNTERS_EX pmc, (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX>()))
                {
                    wsMb = (long)pmc.WorkingSetSize.ToUInt64() / (1024 * 1024);
                    privMb = (long)pmc.PrivateUsage.ToUInt64() / (1024 * 1024);
                }

                Log.LogInfo($"[Memory @ {label}] OS_WorkingSet={wsMb} MB, OS_Private={privMb} MB | MonoUsed={monoUsedMb} MB, MonoHeap={monoHeapMb} MB | UnityNativeAlloc={unityAllocMb} MB, UnityNativeRes={unityResMb} MB");
            }
            catch (Exception ex)
            {
                Log.LogWarning($"Memory log failed: {ex.Message}");
            }
        }

        internal static void LogTopNativeAssets()
        {
            try
            {
                var tex2Ds = Resources.FindObjectsOfTypeAll<Texture2D>();
                long totalTex2D = 0;
                var topTex = new List<(string name, long bytes, int w, int h, TextureFormat fmt, bool readable)>();
                foreach (var t in tex2Ds)
                {
                    if (t == null) continue;
                    long sz = Profiler.GetRuntimeMemorySizeLong(t);
                    totalTex2D += sz;
                    if (sz >= 1024 * 1024)
                    {
                        topTex.Add((t.name, sz, t.width, t.height, t.format, t.isReadable));
                    }
                }
                topTex.Sort((a, b) => b.bytes.CompareTo(a.bytes));

                var rts = Resources.FindObjectsOfTypeAll<RenderTexture>();
                long totalRt = 0;
                var topRt = new List<(string name, long bytes, int w, int h, int depth, RenderTextureFormat fmt)>();
                foreach (var rt in rts)
                {
                    if (rt == null) continue;
                    long sz = Profiler.GetRuntimeMemorySizeLong(rt);
                    totalRt += sz;
                    if (sz >= 1024 * 1024)
                    {
                        topRt.Add((rt.name, sz, rt.width, rt.height, rt.depth, rt.format));
                    }
                }
                topRt.Sort((a, b) => b.bytes.CompareTo(a.bytes));

                var clips = Resources.FindObjectsOfTypeAll<AudioClip>();
                long totalAudio = 0;
                foreach (var c in clips)
                {
                    if (c != null) totalAudio += Profiler.GetRuntimeMemorySizeLong(c);
                }

                Log.LogInfo($"[Assets Summary] Texture2D={totalTex2D / (1024 * 1024)} MB ({tex2Ds.Length}), RenderTexture={totalRt / (1024 * 1024)} MB ({rts.Length}), AudioClip={totalAudio / (1024 * 1024)} MB ({clips.Length})");
                foreach (var item in topTex.Take(6))
                {
                    Log.LogInfo($"  Tex2D: '{item.name}' {item.w}x{item.h} {item.fmt} readable={item.readable} -> {item.bytes / (1024 * 1024)} MB");
                }
                foreach (var item in topRt.Take(6))
                {
                    Log.LogInfo($"  RT: '{item.name}' {item.w}x{item.h} depth={item.depth} {item.fmt} -> {item.bytes / (1024 * 1024)} MB");
                }
            }
            catch (Exception ex)
            {
                Log.LogWarning($"Asset dump failed: {ex.Message}");
            }
        }
    }

    internal static class ComputeTexturePatches
    {
        private static readonly AccessTools.FieldRef<ComputeTextureUpdater, RenderTexture> RefRenderTexture =
            AccessTools.FieldRefAccess<ComputeTextureUpdater, RenderTexture>("renderTexture");

        private static readonly AccessTools.FieldRef<ComputeTextureUpdater, int> RefBlocksPerSide =
            AccessTools.FieldRefAccess<ComputeTextureUpdater, int>("blocksPerSide");

        [HarmonyPatch(typeof(ComputeTextureUpdater), "MarkBlockDirty")]
        [HarmonyPrefix]
        private static bool MarkBlockDirtyPrefix(ComputeTextureUpdater __instance, int block)
        {
            if (!LowMemPlugin.SkipUnreachableOuterBlocks.Value)
            {
                return true;
            }

            WorldManager wm = WorldManager.Instance;
            if (wm == null || !wm.worldGenerationDone)
            {
                return true;
            }

            int bps = RefBlocksPerSide(__instance);
            if (bps <= 0)
            {
                return true;
            }

            int bx = block % bps;
            int by = block / bps;
            if (WorldMemoryPatches.IsUnneededOuterBlock(wm, bx, by))
            {
                return false;
            }

            return true;
        }

        [HarmonyPatch(typeof(ComputeTextureUpdater), "CreateWorldRenderTexture")]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> CreateWorldRenderTextureTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            // Change `new RenderTexture(textureSize, textureSize, 16, RenderTextureFormat.ARGB32)` -> depth = 0
            ConstructorInfo rtCtor = typeof(RenderTexture).GetConstructor(new[] { typeof(int), typeof(int), typeof(int), typeof(RenderTextureFormat) });
            var list = instructions.ToList();
            int patched = 0;

            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].opcode == OpCodes.Newobj && list[i].operand is MethodBase mb && mb == rtCtor)
                {
                    // Depth argument (16) is pushed 2 instructions before Newobj (before format=0)
                    for (int j = Math.Max(0, i - 4); j < i; j++)
                    {
                        if ((list[j].opcode == OpCodes.Ldc_I4_S && Convert.ToInt32(list[j].operand) == 16) ||
                            (list[j].opcode == OpCodes.Ldc_I4 && Convert.ToInt32(list[j].operand) == 16))
                        {
                            list[j] = new CodeInstruction(OpCodes.Ldc_I4_0);
                            patched++;
                            break;
                        }
                    }
                }
            }

            LowMemPlugin.Log.LogInfo($"ComputeTextureUpdater.CreateWorldRenderTexture transpiler: patched depth 16->0 ({patched} site(s)).");
            return list;
        }

        [HarmonyPatch(typeof(ComputeTextureUpdater), "OnDestroy")]
        [HarmonyPostfix]
        private static void OnDestroyPostfix(ComputeTextureUpdater __instance)
        {
            if (!LowMemPlugin.OptimizeRenderTexture.Value)
            {
                return;
            }

            RenderTexture rt = RefRenderTexture(__instance);
            if (rt != null)
            {
                if (rt.IsCreated())
                {
                    rt.Release();
                }
                UnityEngine.Object.Destroy(rt);
                RefRenderTexture(__instance) = null;
                LowMemPlugin.Log.LogInfo("Released world RenderTexture in ComputeTextureUpdater.OnDestroy.");
            }
        }
    }

    internal static class WorldMemoryPatches
    {
        private const uint MEM_RESET = 0x00080000;
        private const uint PAGE_READWRITE = 0x04;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAlloc(IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualUnlock(IntPtr lpAddress, UIntPtr dwSize);

        private static readonly AccessTools.FieldRef<WorldManager, Texture2D[]> RefTreasures =
            AccessTools.FieldRefAccess<WorldManager, Texture2D[]>("treasures");

        private static readonly AccessTools.FieldRef<WorldManager, byte[,]> RefTreasureFlags =
            AccessTools.FieldRefAccess<WorldManager, byte[,]>("treasureFlags");

        private static readonly AccessTools.FieldRef<WorldManager, byte[,]> RefTreasureRedSteps =
            AccessTools.FieldRefAccess<WorldManager, byte[,]>("treasureRedSteps");

        private static readonly AccessTools.FieldRef<WorldManager, int> RefTreasureStartX =
            AccessTools.FieldRefAccess<WorldManager, int>("treasureStartX");

        private static readonly AccessTools.FieldRef<WorldManager, int> RefTreasureStartY =
            AccessTools.FieldRefAccess<WorldManager, int>("treasureStartY");

        private static readonly AccessTools.FieldRef<WorldManager, int> RefMineableTileCount =
            AccessTools.FieldRefAccess<WorldManager, int>("mineableTileCount");

        private static readonly AccessTools.FieldRef<WorldManager, bool> RefUseProceduralColors =
            AccessTools.FieldRefAccess<WorldManager, bool>("useProceduralColors");

        private static readonly AccessTools.FieldRef<WorldManager, bool> RefRequiredBlocksReady =
            AccessTools.FieldRefAccess<WorldManager, bool>("requiredBlocksReady");

        private static readonly AccessTools.FieldRef<WorldManager, bool[,]> RefBlockGenerated =
            AccessTools.FieldRefAccess<WorldManager, bool[,]>("blockGenerated");

        private static Tile[,] _cachedWorldTiles;
        private static int _cachedWorldSize;

        private static WorldManager _maskWorld;
        private static byte[,] _maskTreasureFlagsRef;
        private static bool[,] _blockNeededMask;
        internal static int SkippedOuterBlocks;

        internal static void ResetState()
        {
            _maskWorld = null;
            _maskTreasureFlagsRef = null;
            _blockNeededMask = null;
            SkippedOuterBlocks = 0;
        }

        internal static bool IsUnneededOuterBlock(WorldManager wm, int bx, int by)
        {
            if (_maskWorld != wm || _blockNeededMask == null)
            {
                return false;
            }

            if ((uint)bx >= (uint)_blockNeededMask.GetLength(0) || (uint)by >= (uint)_blockNeededMask.GetLength(1))
            {
                return false;
            }

            if (_blockNeededMask[bx, by])
            {
                return false;
            }

            bool[,] generated = RefBlockGenerated(wm);
            return generated == null || !generated[bx, by];
        }

        internal static unsafe void TrimUnusedWorldTilePages(WorldManager wm)
        {
            Tile[,] tiles = wm.worldTiles;
            bool[,] generated = RefBlockGenerated(wm);
            if (tiles == null || generated == null)
            {
                return;
            }

            int width = tiles.GetLength(0);
            int height = tiles.GetLength(1);
            int blocksX = generated.GetLength(0);
            int blocksY = generated.GetLength(1);
            int tileSize = sizeof(Tile);
            const ulong pageSize = 4096;

            long totalTrimmedBytes = 0;
            int totalRanges = 0;
            int skippedNonZeroPages = 0;

            fixed (Tile* basePtr = &tiles[0, 0])
            {
                byte* baseBytePtr = (byte*)basePtr;
                ulong baseAddr = (ulong)baseBytePtr;

                // Walk row by row (x = 0..width-1). In C# T[width, height], (x, y) is contiguous along y.
                // Group contiguous ungenerated runs of tiles across rows too for maximum page alignment.
                ulong runStartByte = 0;
                ulong runEndByte = 0;
                bool inRun = false;

                void FlushRun()
                {
                    if (!inRun) return;
                    inRun = false;

                    ulong absStart = baseAddr + runStartByte;
                    ulong absEnd = baseAddr + runEndByte;

                    ulong alignedStart = (absStart + pageSize - 1) & ~(pageSize - 1);
                    ulong alignedEnd = absEnd & ~(pageSize - 1);

                    if (alignedEnd <= alignedStart)
                    {
                        return;
                    }

                    // Safety verification: only reset pages that are strictly all-zero.
                    ulong curStart = 0;
                    bool inZeroRange = false;

                    for (ulong p = alignedStart; p < alignedEnd; p += pageSize)
                    {
                        ulong* q = (ulong*)p;
                        bool allZero = true;
                        for (int k = 0; k < 512; k++)
                        {
                            if (q[k] != 0)
                            {
                                allZero = false;
                                break;
                            }
                        }

                        if (allZero)
                        {
                            if (!inZeroRange)
                            {
                                curStart = p;
                                inZeroRange = true;
                            }
                        }
                        else
                        {
                            skippedNonZeroPages++;
                            if (inZeroRange)
                            {
                                ulong len = p - curStart;
                                ResetAndEvict(curStart, len, ref totalTrimmedBytes, ref totalRanges);
                                inZeroRange = false;
                            }
                        }
                    }

                    if (inZeroRange)
                    {
                        ulong len = alignedEnd - curStart;
                        ResetAndEvict(curStart, len, ref totalTrimmedBytes, ref totalRanges);
                    }
                }

                for (int x = 0; x < width; x++)
                {
                    int bx = x / 32;
                    ulong rowBaseByte = (ulong)x * (ulong)height * (ulong)tileSize;

                    for (int by = 0; by < blocksY; by++)
                    {
                        bool isUnused = bx < blocksX && !generated[bx, by];
                        int y0 = by * 32;
                        int y1 = Math.Min(y0 + 32, height);
                        ulong segStart = rowBaseByte + (ulong)y0 * (ulong)tileSize;
                        ulong segEnd = rowBaseByte + (ulong)y1 * (ulong)tileSize;

                        if (isUnused)
                        {
                            if (!inRun)
                            {
                                runStartByte = segStart;
                                runEndByte = segEnd;
                                inRun = true;
                            }
                            else if (segStart == runEndByte)
                            {
                                runEndByte = segEnd;
                            }
                            else
                            {
                                FlushRun();
                                runStartByte = segStart;
                                runEndByte = segEnd;
                                inRun = true;
                            }
                        }
                        else if (inRun)
                        {
                            FlushRun();
                        }
                    }
                }

                FlushRun();
            }

            LowMemPlugin.Log.LogInfo($"TrimUnusedWorldTilePages: evicted {totalTrimmedBytes / (1024 * 1024)} MB across {totalRanges} range(s) from physical RAM (skippedNonZeroPages={skippedNonZeroPages}, sizeof(Tile)={tileSize}).");
        }

        private static void ResetAndEvict(ulong addr, ulong len, ref long totalTrimmedBytes, ref int totalRanges)
        {
            IntPtr ptr = new IntPtr((long)addr);
            UIntPtr size = new UIntPtr(len);
            if (VirtualAlloc(ptr, size, MEM_RESET, PAGE_READWRITE) != IntPtr.Zero)
            {
                VirtualUnlock(ptr, size);
                totalTrimmedBytes += (long)len;
                totalRanges++;
            }
        }

        private static Tile[,] AllocateOrReuseWorldTiles(int width, int height)
        {
            if (LowMemPlugin.ReuseWorldTilesArray.Value &&
                _cachedWorldTiles != null &&
                width == height &&
                _cachedWorldSize == width)
            {
                Array.Clear(_cachedWorldTiles, 0, _cachedWorldTiles.Length);
                LowMemPlugin.Log.LogInfo($"Reused cached worldTiles[{width},{height}] (avoided duplicate 1.47 GB allocation).");
                return _cachedWorldTiles;
            }

            Tile[,] arr = new Tile[width, height];
            if (LowMemPlugin.ReuseWorldTilesArray.Value && width == height)
            {
                _cachedWorldTiles = arr;
                _cachedWorldSize = width;
            }
            LowMemPlugin.Log.LogInfo($"Allocated worldTiles[{width},{height}] (~{(long)width * height * 36L / (1024 * 1024)} MB).");
            return arr;
        }

        internal static IEnumerable<CodeInstruction> ReuseWorldTilesTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            ConstructorInfo tile2DCtor = typeof(Tile[,]).GetConstructor(new[] { typeof(int), typeof(int) });
            MethodInfo helper = typeof(WorldMemoryPatches).GetMethod(nameof(AllocateOrReuseWorldTiles), BindingFlags.Static | BindingFlags.NonPublic);
            int replaced = 0;

            foreach (CodeInstruction inst in instructions)
            {
                if (inst.opcode == OpCodes.Newobj && inst.operand is MethodBase mb && mb == tile2DCtor)
                {
                    yield return new CodeInstruction(OpCodes.Call, helper);
                    replaced++;
                }
                else
                {
                    yield return inst;
                }
            }

            LowMemPlugin.Log.LogInfo($"ReuseWorldTilesTranspiler replaced {replaced} Tile[,] allocation(s).");
        }

        private static IEnumerator EmptyCoroutine()
        {
            yield break;
        }

        [HarmonyPatch(typeof(WorldManager), "Start")]
        [HarmonyPrefix]
        private static bool StartPrefix(WorldManager __instance, ref IEnumerator __result)
        {
            if (!LowMemPlugin.SkipMenuWorldAlloc.Value || SaveSlots.HasActiveSlot)
            {
                return true;
            }

            // On the title screen (no active save slot), skip worldTiles, RenderTexture, and BuildTreasureMask.
            __instance.goldenPixelPositions = new Vector2Int[0];
            __instance.worldTiles = null;
            __instance.physicsChunks = null;
            __instance.visualChunks = null;

            LowMemPlugin.Log.LogInfo("Skipped WorldManager.Start() worldTiles/RenderTexture/treasure allocation on title screen.");
            LowMemPlugin.LogMemoryUsage("title screen");
            __result = EmptyCoroutine();
            return false;
        }

        private static bool ShouldSkipPhysicsChunks()
        {
            return LowMemPlugin.DisableUnusedChunks.Value && BallSimulator.UseGrid;
        }

        private static bool ShouldSkipVisualChunks(WorldManager wm)
        {
            return LowMemPlugin.DisableUnusedChunks.Value && wm.isUsingComputeShader;
        }

        [HarmonyPatch(typeof(WorldManager), "GenerateChunks")]
        [HarmonyPrefix]
        private static bool GenerateChunksPrefix(WorldManager __instance)
        {
            bool skipPhysics = ShouldSkipPhysicsChunks();
            bool skipVisual = ShouldSkipVisualChunks(__instance);

            if (!skipPhysics && !skipVisual)
            {
                return true;
            }

            if (skipPhysics)
            {
                __instance.physicsChunks = null;
            }
            else
            {
                int pCount = __instance.worldSize / __instance.physicsChunkSize;
                __instance.physicsChunks = new Chunk[pCount, pCount];
            }

            if (skipVisual)
            {
                __instance.visualChunks = null;
            }
            else
            {
                int vCount = __instance.worldSize / __instance.visualChunkSize;
                __instance.visualChunks = new Chunk[vCount, vCount];
            }

            LowMemPlugin.Log.LogInfo($"GenerateChunks patched: skipPhysics={skipPhysics}, skipVisual={skipVisual} (worldSize={__instance.worldSize})");
            return false;
        }

        [HarmonyPatch(typeof(WorldManager), "GenerateChunksForBlock")]
        [HarmonyPrefix]
        private static bool GenerateChunksForBlockPrefix(WorldManager __instance, int blockX, int blockY)
        {
            if (!LowMemPlugin.DisableUnusedChunks.Value)
            {
                return true;
            }

            Chunk[,] physicsChunks = __instance.physicsChunks;
            Chunk[,] visualChunks = __instance.visualChunks;

            if (physicsChunks == null && visualChunks == null)
            {
                return false;
            }

            if (physicsChunks != null && visualChunks != null)
            {
                return true;
            }

            int startX = blockX * 32;
            int startY = blockY * 32;
            Tile[,] worldTiles = __instance.worldTiles;

            if (physicsChunks != null)
            {
                int pSize = __instance.physicsChunkSize;
                int pPerBlock = 32 / pSize;
                for (int i = startX / pSize; i < startX / pSize + pPerBlock; i++)
                {
                    for (int j = startY / pSize; j < startY / pSize + pPerBlock; j++)
                    {
                        Chunk chunk = new Chunk
                        {
                            tiles = new Tile[pSize, pSize],
                            coordinates = new Vector2Int(i, j)
                        };
                        for (int k = 0; k < pSize; k++)
                        {
                            for (int l = 0; l < pSize; l++)
                            {
                                chunk.tiles[k, l] = worldTiles[i * pSize + k, j * pSize + l];
                            }
                        }
                        physicsChunks[i, j] = chunk;
                    }
                }
            }

            if (visualChunks != null)
            {
                int vSize = __instance.visualChunkSize;
                int vPerBlock = 32 / vSize;
                for (int m = startX / vSize; m < startX / vSize + vPerBlock; m++)
                {
                    for (int n = startY / vSize; n < startY / vSize + vPerBlock; n++)
                    {
                        Chunk chunk2 = new Chunk
                        {
                            tiles = new Tile[vSize, vSize],
                            coordinates = new Vector2Int(m, n),
                            visual = true
                        };
                        for (int k = 0; k < vSize; k++)
                        {
                            for (int l = 0; l < vSize; l++)
                            {
                                chunk2.tiles[k, l] = worldTiles[m * vSize + k, n * vSize + l];
                            }
                        }
                        visualChunks[m, n] = chunk2;
                    }
                }
            }

            return false;
        }

        [HarmonyPatch(typeof(WorldManager), "UpdateTileInPhysicsChunk")]
        [HarmonyPrefix]
        private static bool UpdateTileInPhysicsChunkPrefix(WorldManager __instance)
        {
            return __instance.physicsChunks != null;
        }

        [HarmonyPatch(typeof(WorldManager), "UpdateTileInVisualChunk")]
        [HarmonyPrefix]
        private static bool UpdateTileInVisualChunkPrefix(WorldManager __instance)
        {
            return __instance.visualChunks != null;
        }

        [HarmonyPatch(typeof(WorldManager), "BuildTreasureMask")]
        [HarmonyPrefix]
        private static bool BuildTreasureMaskPrefix(WorldManager __instance)
        {
            if (!LowMemPlugin.OptimizeTreasureMask.Value)
            {
                return true;
            }

            int worldSize = __instance.worldSize;
            int playableSize = __instance.playableSize;
            int minPlay = Mathf.Max(0, worldSize / 2 - playableSize / 2);
            int maxPlay = Mathf.Min(worldSize, worldSize / 2 + playableSize / 2);
            int playSpan = Mathf.Max(0, maxPlay - minPlay);
            int mineableCount = playSpan * playSpan;

            RefTreasureFlags(__instance) = null;
            RefTreasureRedSteps(__instance) = null;

            Texture2D[] treasures = RefTreasures(__instance);
            if (treasures == null || treasures.Length < 1)
            {
                RefMineableTileCount(__instance) = mineableCount;
                return false;
            }

            Texture2D tex = treasures[WorldManager.treasureIndex];
            int width = tex.width;
            int height = tex.height;
            int startX = worldSize / 2 - width / 2;
            int startY = worldSize / 2 - height / 2;

            RefTreasureStartX(__instance) = startX;
            RefTreasureStartY(__instance) = startY;

            byte[,] flags = new byte[width, height];
            bool needRedSteps = !RefUseProceduralColors(__instance);
            byte[,] redSteps = needRedSteps ? new byte[width, height] : null;

            const int stripRows = 64;
            for (int y0 = 0; y0 < height; y0 += stripRows)
            {
                int rows = Mathf.Min(stripRows, height - y0);
                Color[] pixels = tex.GetPixels(0, y0, width, rows);

                for (int r = 0; r < rows; r++)
                {
                    int j = y0 + r;
                    int rowOffset = r * width;
                    int worldY = startY + j;
                    bool yInPlayable = worldY >= minPlay && worldY < maxPlay;

                    for (int i = 0; i < width; i++)
                    {
                        Color c = pixels[rowOffset + i];
                        if (c.r <= 0.001f && c.g <= 0.001f && c.b <= 0.001f)
                        {
                            continue;
                        }

                        if (c.r > 0.75f && c.g > 0.75f && c.b > 0.75f)
                        {
                            flags[i, j] = 1;
                            if (yInPlayable)
                            {
                                int worldX = startX + i;
                                if (worldX >= minPlay && worldX < maxPlay)
                                {
                                    mineableCount--;
                                }
                            }
                            continue;
                        }

                        byte b = 0;
                        if (c.g > 0.25f && c.g < 0.5f)
                        {
                            b |= 2;
                        }
                        if (c.r > 0f)
                        {
                            b |= 4;
                        }
                        if (c.b > 0.1f && c.b < 0.5f)
                        {
                            b |= 8;
                        }
                        if (c.b > 0.5f)
                        {
                            b |= 16;
                        }
                        if (c.b > 0.75f)
                        {
                            b |= 32;
                        }

                        flags[i, j] = b;
                        if (needRedSteps)
                        {
                            redSteps[i, j] = (byte)Mathf.Clamp(Mathf.FloorToInt((c.r + 0.0025f) * 10f), 0, 10);
                        }
                    }
                }
            }

            RefTreasureFlags(__instance) = flags;
            RefTreasureRedSteps(__instance) = redSteps;
            RefMineableTileCount(__instance) = mineableCount;

            LowMemPlugin.Log.LogInfo($"BuildTreasureMask optimized: {width}x{height} read in {stripRows}-row strips, redStepsAllocated={needRedSteps}, mineable={mineableCount}");

            if (LowMemPlugin.UnloadTreasureTextureAfterMask.Value && tex != null)
            {
                string texName = tex.name;
                Resources.UnloadAsset(tex);
                LowMemPlugin.Log.LogInfo($"Unloaded treasure Texture2D '{texName}' after building mask.");
            }

            if (LowMemPlugin.RunGcAfterStartup.Value)
            {
                LowMemPlugin.RunGc("BuildTreasureMask");
            }

            return false;
        }

        [HarmonyPatch(typeof(WorldManager), "EnsureBlockGenerated")]
        [HarmonyPrefix]
        private static bool EnsureBlockGeneratedPrefix(WorldManager __instance, int bx, int by)
        {
            if (!LowMemPlugin.SkipUnreachableOuterBlocks.Value)
            {
                return true;
            }

            if (!RefRequiredBlocksReady(__instance))
            {
                return true;
            }

            bool[,] generated = RefBlockGenerated(__instance);
            if (generated == null || generated[bx, by])
            {
                return true;
            }

            EnsureBlockNeededMask(__instance);
            if (_blockNeededMask != null && !_blockNeededMask[bx, by])
            {
                SkippedOuterBlocks++;
                return false;
            }

            return true;
        }

        private static void EnsureBlockNeededMask(WorldManager wm)
        {
            byte[,] treasureFlags = RefTreasureFlags(wm);
            if (_maskWorld == wm && _maskTreasureFlagsRef == treasureFlags && _blockNeededMask != null)
            {
                return;
            }

            _maskWorld = wm;
            _maskTreasureFlagsRef = treasureFlags;

            int worldSize = wm.worldSize;
            int playableSize = wm.playableSize;
            int blocks = worldSize / 32;
            int minPlay = worldSize / 2 - playableSize / 2;
            int maxPlay = worldSize / 2 + playableSize / 2;

            int tStartX = RefTreasureStartX(wm);
            int tStartY = RefTreasureStartY(wm);
            int tW = treasureFlags?.GetLength(0) ?? 0;
            int tH = treasureFlags?.GetLength(1) ?? 0;

            bool[,] rawPlayable = new bool[blocks, blocks];
            for (int bx = 0; bx < blocks; bx++)
            {
                int x0 = bx * 32;
                int x1 = x0 + 32;
                if (x1 <= minPlay || x0 >= maxPlay)
                {
                    continue;
                }

                for (int by = 0; by < blocks; by++)
                {
                    int y0 = by * 32;
                    int y1 = y0 + 32;
                    if (y1 <= minPlay || y0 >= maxPlay)
                    {
                        continue;
                    }

                    bool hasPlayable = false;
                    int px0 = Mathf.Max(x0, minPlay);
                    int px1 = Mathf.Min(x1, maxPlay);
                    int py0 = Mathf.Max(y0, minPlay);
                    int py1 = Mathf.Min(y1, maxPlay);

                    if (treasureFlags == null)
                    {
                        hasPlayable = true;
                    }
                    else
                    {
                        for (int x = px0; x < px1 && !hasPlayable; x++)
                        {
                            int tx = x - tStartX;
                            bool txValid = (uint)tx < (uint)tW;
                            for (int y = py0; y < py1; y++)
                            {
                                if (!txValid)
                                {
                                    hasPlayable = true;
                                    break;
                                }
                                int ty = y - tStartY;
                                if ((uint)ty >= (uint)tH || (treasureFlags[tx, ty] & 1) == 0)
                                {
                                    hasPlayable = true;
                                    break;
                                }
                            }
                        }
                    }

                    rawPlayable[bx, by] = hasPlayable;
                }
            }

            bool[,] needed = new bool[blocks, blocks];
            int neededCount = 0;
            for (int bx = 0; bx < blocks; bx++)
            {
                for (int by = 0; by < blocks; by++)
                {
                    bool any = false;
                    int nx0 = Mathf.Max(0, bx - 1);
                    int nx1 = Mathf.Min(blocks - 1, bx + 1);
                    int ny0 = Mathf.Max(0, by - 1);
                    int ny1 = Mathf.Min(blocks - 1, by + 1);

                    for (int nx = nx0; nx <= nx1 && !any; nx++)
                    {
                        for (int ny = ny0; ny <= ny1; ny++)
                        {
                            if (rawPlayable[nx, ny])
                            {
                                any = true;
                                break;
                            }
                        }
                    }

                    needed[bx, by] = any;
                    if (any)
                    {
                        neededCount++;
                    }
                }
            }

            _blockNeededMask = needed;
            int totalBlocks = blocks * blocks;
            LowMemPlugin.Log.LogInfo($"Playable block mask ready: {neededCount}/{totalBlocks} blocks needed ({totalBlocks - neededCount} outer blocks will be skipped).");
        }
    }

    internal static class ChunkManagerGuardPatches
    {
        [HarmonyPatch(typeof(ChunkManager), "EnteredChunk")]
        [HarmonyPrefix]
        private static bool EnteredChunkPrefix(bool visual)
        {
            WorldManager wm = WorldManager.Instance;
            if (wm == null)
            {
                return false;
            }
            return visual ? wm.visualChunks != null : wm.physicsChunks != null;
        }

        [HarmonyPatch(typeof(ChunkManager), "LeftChunk")]
        [HarmonyPrefix]
        private static bool LeftChunkPrefix(bool visual)
        {
            WorldManager wm = WorldManager.Instance;
            if (wm == null)
            {
                return false;
            }
            return visual ? wm.visualChunks != null : wm.physicsChunks != null;
        }
    }
}
