using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace TenMillionPixelsSmartHoming
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class SmartHomingPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.custom.tenmillionpixels.smarthoming";
        public const string PluginName = "10 Million Pixels Smart Homing";
        public const string PluginVersion = "1.3.0";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> RequireGoldenPixel;
        internal static ConfigEntry<float> MinProgressPercent;
        internal static ConfigEntry<float> IdleSecondsBeforeHoming;
        internal static ConfigEntry<float> TurnRateDegPerSec;
        internal static ConfigEntry<bool> AffectDirectionalBalls;
        internal static ConfigEntry<bool> EnableStuckWarp;
        internal static ConfigEntry<float> StuckWarpIdleSeconds;
        internal static ConfigEntry<KeyCode> ToggleKey;

        private Harmony _harmony;

        private void Awake()
        {
            Log = Logger;

            Enabled = Config.Bind(
                "General",
                "Enabled",
                true,
                "Enable Smart Homing for endgame pixel cleanup.");

            RequireGoldenPixel = Config.Bind(
                "UnlockCondition",
                "RequireGoldenPixel",
                true,
                "Require the Golden Pixel to be found before Smart Homing activates.");

            MinProgressPercent = Config.Bind(
                "UnlockCondition",
                "MinProgressPercent",
                90f,
                new ConfigDescription(
                    "Minimum cleared percentage (0-100) required before Smart Homing activates.",
                    new AcceptableValueRange<float>(0f, 100f)));

            IdleSecondsBeforeHoming = Config.Bind(
                "Behavior",
                "IdleSecondsBeforeHoming",
                0.15f,
                new ConfigDescription(
                    "Seconds a ball must travel without hitting a tile before Smart Homing steers it toward remaining pixels.",
                    new AcceptableValueRange<float>(0f, 10f)));

            TurnRateDegPerSec = Config.Bind(
                "Behavior",
                "TurnRateDegPerSec",
                900f,
                new ConfigDescription(
                    "Base steering turn rate in degrees per second (automatically scaled by ball speed and proximity to target).",
                    new AcceptableValueRange<float>(60f, 7200f)));

            AffectDirectionalBalls = Config.Bind(
                "Behavior",
                "AffectDirectionalBalls",
                true,
                "Allow Smart Homing to steer axis-locked directional balls during cleanup.");

            EnableStuckWarp = Config.Bind(
                "Warp",
                "EnableStuckWarp",
                true,
                "Warp balls that cannot reach a target (idle too long or repeatedly blocked by unbreakable walls) to an adjacent empty tile facing a remaining pixel.");

            StuckWarpIdleSeconds = Config.Bind(
                "Warp",
                "StuckWarpIdleSeconds",
                2.5f,
                new ConfigDescription(
                    "Seconds a ball can travel without hitting a mineable pixel before warping near a remaining pixel.",
                    new AcceptableValueRange<float>(0.5f, 30f)));

            ToggleKey = Config.Bind(
                "General",
                "ToggleKey",
                KeyCode.F7,
                "Hotkey to toggle Smart Homing on/off in-game (set to None to disable).");

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll(typeof(SmartHomingPatches));

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded. Condition: GoldenPixel={RequireGoldenPixel.Value}, Progress>={MinProgressPercent.Value:0.#}%");
        }

        private void Update()
        {
            if (ToggleKey.Value != KeyCode.None && Input.GetKeyDown(ToggleKey.Value))
            {
                Enabled.Value = !Enabled.Value;
                Log.LogInfo($"Smart Homing toggled: {(Enabled.Value ? "ON" : "OFF")}");
            }

            HomingTracker.TickMaintenance();
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
            HomingTracker.Reset();
        }
    }

    internal static class HomingTracker
    {
        private struct BallTarget
        {
            public int TileX;
            public int TileY;
            public float AssignedTime;
            public float DetourUntil;
            public int WallHits;
            public bool Valid;
        }

        private static readonly AccessTools.FieldRef<WorldManager, bool[,]> RefBlockGenerated =
            AccessTools.FieldRefAccess<WorldManager, bool[,]>("blockGenerated");

        private static WorldManager _world;
        private static int _blocksPerSide;
        private static int[,] _blockCounts;
        private static int[,] _blockListIndex;
        private static readonly List<Vector2Int> NonEmptyBlocks = new List<Vector2Int>(4096);
        private static readonly Dictionary<int, BallTarget> BallTargets = new Dictionary<int, BallTarget>(1024);

        private static bool _indexBuilt;
        private static bool _loggedActive;
        private static float _lastPruneTime;
        private static float _lastRescanTime;
        private static int _steeredCountThisWindow;
        private static float _lastStatsLogTime;

        internal static void Reset()
        {
            _world = null;
            _blocksPerSide = 0;
            _blockCounts = null;
            _blockListIndex = null;
            NonEmptyBlocks.Clear();
            BallTargets.Clear();
            _indexBuilt = false;
            _loggedActive = false;
            _steeredCountThisWindow = 0;
        }

        internal static bool IsHomingActive(WorldManager wm)
        {
            if (!SmartHomingPlugin.Enabled.Value)
            {
                return false;
            }

            if (wm == null || wm.isMainMenu || wm.worldTiles == null)
            {
                return false;
            }

            PointsManager pm = PointsManager.Instance;
            if (pm == null || pm.isMainMenu || pm.totalPixelsFromStart <= 0)
            {
                return false;
            }

            if (SmartHomingPlugin.RequireGoldenPixel.Value && pm.foundGoldenPixel != 1)
            {
                return false;
            }

            double pct = (double)pm.totalPixelsMined * 100.0 / pm.totalPixelsFromStart;
            if (pct < SmartHomingPlugin.MinProgressPercent.Value)
            {
                return false;
            }

            if (pm.totalPixelsMined >= pm.totalPixelsFromStart)
            {
                return false;
            }

            if (_world != wm)
            {
                Reset();
                _world = wm;
            }

            if (!_indexBuilt)
            {
                RebuildIndex(wm);
            }

            if (!_loggedActive && _indexBuilt)
            {
                _loggedActive = true;
                _lastStatsLogTime = Time.time;
                SmartHomingPlugin.Log.LogInfo($"Smart Homing ACTIVE ({pct:0.00}% cleared, {NonEmptyBlocks.Count} blocks with remaining pixels).");
                LogBallComposition();
            }

            return NonEmptyBlocks.Count > 0;
        }

        private static void LogBallComposition()
        {
            try
            {
                var list = BallManager.Instance?.ballList;
                if (list == null) return;
                int total = 0, grid = 0, axisLocked = 0, gravity = 0, special = 0;
                float speedSum = 0f;
                for (int i = 0; i < list.Count; i++)
                {
                    Ball b = list[i];
                    if (b == null) continue;
                    total++;
                    if (b.UsesGrid) grid++;
                    if (b.axisLock != 0) axisLocked++;
                    if (b.isGravityBall) gravity++;
                    if (b.isGoldenBall) special++;
                    speedSum += b.simVelocity.magnitude;
                }
                float avgSpd = (total > 0) ? (speedSum / total) : 0f;
                SmartHomingPlugin.Log.LogInfo($"[Balls] total={total}, grid={grid}, axisLocked={axisLocked}, gravity={gravity}, golden={special}, avgSpeed={avgSpd:0.0}");
            }
            catch
            {
                // Ignore
            }
        }

        internal static void TickMaintenance()
        {
            WorldManager wm = WorldManager.Instance;
            if (wm != _world && _world != null)
            {
                Reset();
                return;
            }

            if (!_indexBuilt || wm == null)
            {
                return;
            }

            float now = Time.time;
            if (now - _lastPruneTime > 15f)
            {
                _lastPruneTime = now;
                if (BallTargets.Count > 2048)
                {
                    BallTargets.Clear();
                }
            }

            if (_loggedActive && now - _lastStatsLogTime > 10f)
            {
                _lastStatsLogTime = now;
                SmartHomingPlugin.Log.LogInfo($"[SmartHoming] remainingBlocks={NonEmptyBlocks.Count}, activeTargets={BallTargets.Count}, steerTicks(10s)={_steeredCountThisWindow}");
                _steeredCountThisWindow = 0;
            }

            if (NonEmptyBlocks.Count == 0 && now - _lastRescanTime > 3f)
            {
                PointsManager pm = PointsManager.Instance;
                if (pm != null && pm.totalPixelsMined < pm.totalPixelsFromStart)
                {
                    _lastRescanTime = now;
                    RebuildIndex(wm);
                }
            }
        }

        private static bool IsMineableTile(in Tile tile)
        {
            // Only target exposed surface tiles (hasCollider == true).
            // Tiles behind the unbreakable outer wall (type == 1000) can become isVisible via MakeTileVisible/DimmlyVisible,
            // but they never get hasCollider == true, so this completely prevents targeting unreachable outer-wall pockets.
            return tile.type > 0 && tile.type != 1000 && tile.hasCollider;
        }

        internal static void OnTileBecameReachable(WorldManager wm, int x, int y)
        {
            if (!_indexBuilt || wm != _world || _blockCounts == null)
            {
                return;
            }

            int bx = x / 32;
            int by = y / 32;
            if ((uint)bx >= (uint)_blocksPerSide || (uint)by >= (uint)_blocksPerSide)
            {
                return;
            }

            int c = _blockCounts[bx, by];
            if (c == 0 && _blockListIndex[bx, by] < 0)
            {
                _blockListIndex[bx, by] = NonEmptyBlocks.Count;
                NonEmptyBlocks.Add(new Vector2Int(bx, by));
            }
            _blockCounts[bx, by] = c + 1;
        }

        private static void RebuildIndex(WorldManager wm)
        {
            Tile[,] tiles = wm.worldTiles;
            bool[,] generated = RefBlockGenerated(wm);
            if (tiles == null || generated == null)
            {
                return;
            }

            int worldSize = wm.worldSize;
            int blocks = worldSize / 32;
            _blocksPerSide = blocks;
            _blockCounts = new int[blocks, blocks];
            _blockListIndex = new int[blocks, blocks];
            NonEmptyBlocks.Clear();
            BallTargets.Clear();

            for (int bx = 0; bx < blocks; bx++)
            {
                for (int by = 0; by < blocks; by++)
                {
                    _blockListIndex[bx, by] = -1;
                    if (!generated[bx, by])
                    {
                        continue;
                    }

                    int x0 = bx * 32;
                    int y0 = by * 32;
                    int count = 0;
                    for (int x = x0; x < x0 + 32; x++)
                    {
                        for (int y = y0; y < y0 + 32; y++)
                        {
                            if (IsMineableTile(in tiles[x, y]))
                            {
                                count++;
                            }
                        }
                    }

                    if (count > 0)
                    {
                        _blockCounts[bx, by] = count;
                        _blockListIndex[bx, by] = NonEmptyBlocks.Count;
                        NonEmptyBlocks.Add(new Vector2Int(bx, by));
                    }
                }
            }

            _indexBuilt = true;
        }

        internal static void OnTileBroken(WorldManager wm, int x, int y)
        {
            if (!_indexBuilt || wm != _world || _blockCounts == null)
            {
                return;
            }

            int bx = x / 32;
            int by = y / 32;
            if ((uint)bx >= (uint)_blocksPerSide || (uint)by >= (uint)_blocksPerSide)
            {
                return;
            }

            int c = _blockCounts[bx, by];
            if (c <= 0)
            {
                return;
            }

            c--;
            _blockCounts[bx, by] = c;
            if (c == 0)
            {
                RemoveBlockFromList(bx, by);
            }
        }

        private static void RemoveBlockFromList(int bx, int by)
        {
            int idx = _blockListIndex[bx, by];
            if (idx < 0 || idx >= NonEmptyBlocks.Count)
            {
                return;
            }

            int lastIdx = NonEmptyBlocks.Count - 1;
            if (idx != lastIdx)
            {
                Vector2Int moved = NonEmptyBlocks[lastIdx];
                NonEmptyBlocks[idx] = moved;
                _blockListIndex[moved.x, moved.y] = idx;
            }
            NonEmptyBlocks.RemoveAt(lastIdx);
            _blockListIndex[bx, by] = -1;
        }

        internal static void OnBallTileHit(Ball ball, int tileType, Vector2 normal)
        {
            if (ball == null || !_indexBuilt)
            {
                return;
            }

            int ballId = ball.GetInstanceID();
            if (!BallTargets.TryGetValue(ballId, out BallTarget target))
            {
                return;
            }

            if (tileType == 1000)
            {
                target.WallHits++;
                if (target.WallHits >= 2)
                {
                    // Ball is bouncing against an unbreakable wall between itself and its target.
                    // Pause homing briefly and slide along the wall tangent to go around it.
                    float detourSec = Mathf.Min(0.25f + target.WallHits * 0.1f, 0.75f);
                    target.DetourUntil = Time.time + detourSec;

                    Vector2 vel = ball.simVelocity;
                    float speed = vel.magnitude;
                    if (speed > 1e-4f)
                    {
                        Vector2 tangent = new Vector2(-normal.y, normal.x);
                        // Alternate tangent direction per hit / ball so balls sweep both sides of obstacles.
                        if (((ballId + target.WallHits) & 1) == 0)
                        {
                            tangent = -tangent;
                        }
                        Vector2 escapeDir = (tangent * 0.85f + normal * 0.55f).normalized;
                        ball.simVelocity = escapeDir * speed;
                    }

                    // After several wall hits, drop current target so it can pick a clearer one after detouring.
                    if (target.WallHits >= 4)
                    {
                        target.Valid = false;
                        target.WallHits = 0;
                    }
                }
                BallTargets[ballId] = target;
            }
            else if (tileType > 0)
            {
                target.WallHits = 0;
                target.DetourUntil = 0f;
                BallTargets[ballId] = target;
            }
        }

        internal static void SteerBall(Ball ball, float dt)
        {
            if (ball == null || !ball.UsesGrid || ball.isGoldenBall || ball.IsAttracted)
            {
                return;
            }

            if (ball.axisLock != 0)
            {
                if (!SmartHomingPlugin.AffectDirectionalBalls.Value)
                {
                    return;
                }
            }

            PhysicsAgent agent = ball.Agent;
            if (agent == null)
            {
                return;
            }

            UpgradeManager.BallColor color = agent.BallColor;
            if (color == UpgradeManager.BallColor.Golden || color == UpgradeManager.BallColor.Silver)
            {
                return;
            }

            float idle = agent.timeSinceCollision;
            if (idle < SmartHomingPlugin.IdleSecondsBeforeHoming.Value)
            {
                return;
            }

            WorldManager wm = WorldManager.Instance;
            if (!IsHomingActive(wm))
            {
                return;
            }

            // Release axisLock if directional ball steering is enabled, otherwise BallSimulator.Move zeroes one axis.
            if (ball.axisLock != 0 && SmartHomingPlugin.AffectDirectionalBalls.Value)
            {
                ball.axisLock = 0;
            }

            Vector2 vel = ball.simVelocity;
            float speed = vel.magnitude;
            if (speed < 1e-4f)
            {
                return;
            }

            int ballId = ball.GetInstanceID();
            float now = Time.time;
            float half = wm.worldSize * 0.5f;
            Tile[,] tiles = wm.worldTiles;

            if (BallTargets.TryGetValue(ballId, out BallTarget target))
            {
                if (now < target.DetourUntil)
                {
                    return;
                }
            }

            if (!target.Valid ||
                now - target.AssignedTime > 0.5f ||
                !IsMineableTile(in tiles[target.TileX, target.TileY]))
            {
                if (!TryPickTargetForBall(wm, ball.simPosition, half, ballId, out int tx, out int ty))
                {
                    return;
                }

                target.TileX = tx;
                target.TileY = ty;
                target.AssignedTime = now;
                target.Valid = true;
                BallTargets[ballId] = target;
            }

            if (SmartHomingPlugin.EnableStuckWarp.Value &&
                (idle >= SmartHomingPlugin.StuckWarpIdleSeconds.Value || target.WallHits >= 4))
            {
                if (TryWarpBallToTarget(wm, ball, agent, target.TileX, target.TileY, half, speed))
                {
                    target.WallHits = 0;
                    target.DetourUntil = 0f;
                    target.AssignedTime = now;
                    BallTargets[ballId] = target;
                    return;
                }
            }

            Vector2 targetWorld = new Vector2(target.TileX - half + 0.5f, target.TileY - half + 0.5f);
            Vector2 toTarget = targetWorld - ball.simPosition;
            float distSq = toTarget.sqrMagnitude;
            if (distSq < 1e-6f)
            {
                return;
            }

            float dist = Mathf.Sqrt(distSq);
            Vector2 desiredDir = toTarget / dist;
            Vector2 curDir = vel / speed;

            // Scale turn rate with ball speed (fast endgame balls need tighter angular velocity)
            // and boost strongly when close or when idle for a bit so balls snap cleanly into single pixels.
            float speedScale = Mathf.Clamp(speed / 25f, 1f, 6f);
            float turnDeg = SmartHomingPlugin.TurnRateDegPerSec.Value * speedScale;
            if (dist < 40f)
            {
                float proximityBoost = Mathf.Lerp(5.0f, 1.0f, dist / 40f);
                turnDeg *= proximityBoost;
            }

            float maxAngleRad = turnDeg * Mathf.Deg2Rad * dt;
            float dot = Mathf.Clamp(Vector2.Dot(curDir, desiredDir), -1f, 1f);
            float angle = Mathf.Acos(dot);

            Vector2 newDir;
            // Snap directly onto target if close enough or after sustained idle travel
            if (angle <= maxAngleRad || dist < Mathf.Max(2.5f, speed * dt * 2.5f) || idle > SmartHomingPlugin.IdleSecondsBeforeHoming.Value + 0.5f)
            {
                newDir = desiredDir;
            }
            else
            {
                float cross = curDir.x * desiredDir.y - curDir.y * desiredDir.x;
                float step = (cross >= 0f) ? maxAngleRad : -maxAngleRad;
                float cos = Mathf.Cos(step);
                float sin = Mathf.Sin(step);
                newDir = new Vector2(curDir.x * cos - curDir.y * sin, curDir.x * sin + curDir.y * cos).normalized;
            }

            ball.simVelocity = newDir * speed;
            _steeredCountThisWindow++;
        }

        private static readonly Vector2Int[] CardinalDirs =
        {
            new Vector2Int(1, 0),
            new Vector2Int(-1, 0),
            new Vector2Int(0, 1),
            new Vector2Int(0, -1)
        };

        private static bool TryWarpBallToTarget(WorldManager wm, Ball ball, PhysicsAgent agent, int tx, int ty, float half, float speed)
        {
            Tile[,] tiles = wm.worldTiles;
            int size = wm.worldSize;

            // Find an adjacent empty tile (type == 0) next to the target pixel.
            int offset = (int)((uint)ball.GetInstanceID() & 3u);
            int emptyX = -1;
            int emptyY = -1;
            int dirX = 0;
            int dirY = 0;

            for (int i = 0; i < 4; i++)
            {
                Vector2Int d = CardinalDirs[(i + offset) & 3];
                int nx = tx + d.x;
                int ny = ty + d.y;
                if ((uint)nx < (uint)size && (uint)ny < (uint)size && tiles[nx, ny].type == 0)
                {
                    emptyX = nx;
                    emptyY = ny;
                    dirX = d.x;
                    dirY = d.y;
                    break;
                }
            }

            if (emptyX < 0)
            {
                return false;
            }

            // If a second empty tile exists further out in the same direction, spawn slightly further back for a clean approach.
            int nx2 = emptyX + dirX;
            int ny2 = emptyY + dirY;
            float spawnTileX = emptyX + 0.5f;
            float spawnTileY = emptyY + 0.5f;
            if ((uint)nx2 < (uint)size && (uint)ny2 < (uint)size && tiles[nx2, ny2].type == 0)
            {
                spawnTileX += dirX * 0.5f;
                spawnTileY += dirY * 0.5f;
            }

            Vector2 warpPos = new Vector2(spawnTileX - half, spawnTileY - half);
            Vector2 targetWorld = new Vector2(tx - half + 0.5f, ty - half + 0.5f);
            Vector2 aimDir = (targetWorld - warpPos).normalized;

            ball.simPosition = warpPos;
            ball.lastWrittenPosition = warpPos;
            if (ball.cachedTransform != null)
            {
                ball.cachedTransform.position = new Vector3(warpPos.x, warpPos.y, ball.simZ);
            }
            ball.simVelocity = aimDir * speed;
            agent.timeSinceCollision = 0f;

            TrailRenderer trail = ball.GetComponent<TrailRenderer>();
            if (trail != null)
            {
                trail.Clear();
            }

            return true;
        }

        private static bool TryPickTargetForBall(WorldManager wm, Vector2 ballPos, float half, int ballId, out int tx, out int ty)
        {
            tx = 0;
            ty = 0;
            int count = NonEmptyBlocks.Count;
            if (count == 0)
            {
                return false;
            }

            int ballTileX = Mathf.Clamp(Mathf.FloorToInt(ballPos.x + half), 0, wm.worldSize - 1);
            int ballTileY = Mathf.Clamp(Mathf.FloorToInt(ballPos.y + half), 0, wm.worldSize - 1);
            int ballBx = ballTileX / 32;
            int ballBy = ballTileY / 32;

            int chosenBx = -1;
            int chosenBy = -1;

            // 1. If the ball's own block has remaining exposed tiles, pick the exact nearest tile immediately.
            if (_blockCounts[ballBx, ballBy] > 0)
            {
                chosenBx = ballBx;
                chosenBy = ballBy;
            }

            // 2. Otherwise, check local ring (radius 1..3 blocks) first for O(1) fast path on pure Euclidean distance.
            if (chosenBx < 0)
            {
                int bestLocalDistSq = int.MaxValue;
                for (int r = 1; r <= 3 && chosenBx < 0; r++)
                {
                    int minX = Mathf.Max(0, ballBx - r);
                    int maxX = Mathf.Min(_blocksPerSide - 1, ballBx + r);
                    int minY = Mathf.Max(0, ballBy - r);
                    int maxY = Mathf.Min(_blocksPerSide - 1, ballBy + r);

                    for (int bx = minX; bx <= maxX; bx++)
                    {
                        for (int by = minY; by <= maxY; by++)
                        {
                            if (bx > minX && bx < maxX && by > minY && by < maxY)
                            {
                                continue;
                            }
                            if (_blockCounts[bx, by] <= 0)
                            {
                                continue;
                            }

                            int dx = bx - ballBx;
                            int dy = by - ballBy;
                            int dSq = dx * dx + dy * dy;
                            if (dSq < bestLocalDistSq)
                            {
                                bestLocalDistSq = dSq;
                                chosenBx = bx;
                                chosenBy = by;
                            }
                        }
                    }
                }
            }

            // 3. Exact nearest-block search across all NonEmptyBlocks (pure Euclidean distance, no random sampling).
            if (chosenBx < 0)
            {
                int bestDistSq = int.MaxValue;
                for (int i = 0; i < count; i++)
                {
                    Vector2Int b = NonEmptyBlocks[i];
                    if (_blockCounts[b.x, b.y] <= 0)
                    {
                        continue;
                    }
                    int dx = b.x - ballBx;
                    int dy = b.y - ballBy;
                    int dSq = dx * dx + dy * dy;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        chosenBx = b.x;
                        chosenBy = b.y;
                    }
                }
            }

            if (chosenBx < 0)
            {
                return false;
            }

            if (TryFindTileInBlock(wm.worldTiles, chosenBx, chosenBy, ballTileX, ballTileY, ballId, out tx, out ty))
            {
                return true;
            }

            _blockCounts[chosenBx, chosenBy] = 0;
            RemoveBlockFromList(chosenBx, chosenBy);
            return false;
        }

        private static bool TryFindTileInBlock(Tile[,] tiles, int bx, int by, int refX, int refY, int ballId, out int outX, out int outY)
        {
            int x0 = bx * 32;
            int y0 = by * 32;
            int bestX = -1;
            int bestY = -1;
            int bestDistSq = int.MaxValue;

            int startOffset = (int)((uint)ballId % 32u);
            for (int ix = 0; ix < 32; ix++)
            {
                int x = x0 + ((ix + startOffset) & 31);
                for (int iy = 0; iy < 32; iy++)
                {
                    int y = y0 + iy;
                    if (!IsMineableTile(in tiles[x, y]))
                    {
                        continue;
                    }

                    int dx = x - refX;
                    int dy = y - refY;
                    int dSq = dx * dx + dy * dy;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestX = x;
                        bestY = y;
                        if (dSq <= 4)
                        {
                            outX = bestX;
                            outY = bestY;
                            return true;
                        }
                    }
                }
            }

            if (bestX >= 0)
            {
                outX = bestX;
                outY = bestY;
                return true;
            }

            outX = 0;
            outY = 0;
            return false;
        }

        private static int Hash(int a, int b, int c)
        {
            unchecked
            {
                int h = a * 374761393 + b * 668265263 + c * 1442695041;
                h = (h ^ (h >> 13)) * 1274126177;
                return h ^ (h >> 16);
            }
        }
    }

    internal static class SmartHomingPatches
    {
        [HarmonyPatch(typeof(Ball), "SimulationTick")]
        [HarmonyPostfix]
        private static void SimulationTickPostfix(Ball __instance, float dt)
        {
            HomingTracker.SteerBall(__instance, dt);
        }

        [HarmonyPatch(typeof(Ball), "RegisterTileHit")]
        [HarmonyPostfix]
        private static void RegisterTileHitPostfix(Ball __instance, int tileType, Vector2 normal)
        {
            HomingTracker.OnBallTileHit(__instance, tileType, normal);
        }

        [HarmonyPatch(typeof(WorldManager), "BreakTile")]
        [HarmonyPrefix]
        private static void BreakTilePrefix(WorldManager __instance, int xCoord, int yCoord, out bool __state)
        {
            __state = false;
            if (__instance.worldTiles == null)
            {
                return;
            }
            Tile tile = __instance.worldTiles[xCoord, yCoord];
            __state = tile.type > 0 && tile.type != 1000 && tile.hasCollider;
        }

        [HarmonyPatch(typeof(WorldManager), "BreakTile")]
        [HarmonyPostfix]
        private static void BreakTilePostfix(WorldManager __instance, int xCoord, int yCoord, bool __state)
        {
            if (__state && __instance.worldTiles != null && __instance.worldTiles[xCoord, yCoord].type == 0)
            {
                HomingTracker.OnTileBroken(__instance, xCoord, yCoord);
            }
        }

        [HarmonyPatch(typeof(WorldManager), "MakeTileCollidable")]
        [HarmonyPrefix]
        private static void MakeTileCollidablePrefix(WorldManager __instance, int x, int y, out bool __state)
        {
            __state = false;
            if (__instance.worldTiles == null) return;
            Tile tile = __instance.worldTiles[x, y];
            __state = tile.type > 0 && tile.type != 1000 && !tile.hasCollider;
        }

        [HarmonyPatch(typeof(WorldManager), "MakeTileCollidable")]
        [HarmonyPostfix]
        private static void MakeTileCollidablePostfix(WorldManager __instance, int x, int y, bool __state)
        {
            if (__state && __instance.worldTiles != null && __instance.worldTiles[x, y].hasCollider)
            {
                HomingTracker.OnTileBecameReachable(__instance, x, y);
            }
        }
    }
}
