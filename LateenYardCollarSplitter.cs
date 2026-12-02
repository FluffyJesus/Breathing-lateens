using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterLateens
{
    /// <summary>
    /// Automatically separates the mast-collar / parrel ring triangle island(s) baked inside Sailwind's
    /// lateen yard mesh ('boom' / 'Cylinder_*') into a static proxy GameObject parented to sail.transform,
    /// so the collar stays cleanly seated around the mast instead of tilting or shifting off the mast
    /// during yard pitching and yard dipping.
    /// </summary>
    internal sealed class LateenYardCollarSplitter : IDisposable
    {
        private readonly Sail _sail;
        private readonly Transform _visualRoot;

        private Transform _yardMeshTransform;
        private MeshFilter _yardMeshFilter;
        private Mesh _originalYardMesh;
        private Mesh _yardOnlyMesh;
        private Mesh _collarOnlyMesh;
        private GameObject _collarProxyObj;

        // Collar proxy's neutral transform relative to _visualRoot (captured before any pitch/dip)
        private Vector3 _collarInVisualPos;
        private Quaternion _collarInVisualRot;
        private Vector3 _collarInVisualScale;
        private bool _isSplit;

        private static readonly HashSet<int> LoggedPrefabs = new HashSet<int>();

        public bool IsSplit => _isSplit;

        public LateenYardCollarSplitter(Sail sail, Transform visualRoot)
        {
            _sail = sail;
            _visualRoot = visualRoot;
            TrySplit();
        }

        private void TrySplit()
        {
            if (_sail == null || _visualRoot == null) return;

            MeshFilter yardMf = FindYardMeshFilter(_visualRoot);
            if (yardMf == null || yardMf.sharedMesh == null) return;

            MeshRenderer yardMr = yardMf.GetComponent<MeshRenderer>();
            if (yardMr == null || !yardMr.enabled) return;

            Mesh src = yardMf.sharedMesh;
            if (!src.isReadable)
            {
                Plugin.Log.LogWarning($"Yard mesh '{src.name}' on '{_sail.sailName}' is not readable; skipping collar split.");
                return;
            }

            Vector3[] verts = src.vertices;
            int[] tris = src.triangles;
            if (verts == null || tris == null || verts.Length < 12 || tris.Length < 12) return;

            Transform yardTf = yardMf.transform;

            // 1) Weld spatially coincident vertices (UV seams) and group connected triangles via Union-Find
            int vCount = verts.Length;
            int[] parent = new int[vCount];
            for (int i = 0; i < vCount; i++) parent[i] = i;

            int Find(int x)
            {
                while (parent[x] != x)
                {
                    parent[x] = parent[parent[x]];
                    x = parent[x];
                }
                return x;
            }

            void Union(int a, int b)
            {
                int ra = Find(a);
                int rb = Find(b);
                if (ra != rb) parent[ra] = rb;
            }

            var posMap = new Dictionary<long, int>(vCount);
            for (int i = 0; i < vCount; i++)
            {
                Vector3 v = verts[i];
                long kx = (long)Mathf.RoundToInt(v.x * 500f);
                long ky = (long)Mathf.RoundToInt(v.y * 500f);
                long kz = (long)Mathf.RoundToInt(v.z * 500f);
                long key = (kx * 73856093L) ^ (ky * 19349663L) ^ (kz * 83492791L);
                if (posMap.TryGetValue(key, out int firstIdx))
                {
                    // Guard against hash collision with exact distance check
                    if ((verts[firstIdx] - v).sqrMagnitude < 1e-5f)
                    {
                        Union(firstIdx, i);
                    }
                }
                else
                {
                    posMap[key] = i;
                }
            }

            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                Union(tris[t], tris[t + 1]);
                Union(tris[t + 1], tris[t + 2]);
            }

            // 2) Compute bounds of each connected island in sail.transform local space (origin = mast axis!)
            Matrix4x4 yardToSail = _sail.transform.worldToLocalMatrix * yardTf.localToWorldMatrix;
            var islandBounds = new Dictionary<int, Bounds>();
            var islandTriCounts = new Dictionary<int, int>();

            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int root = Find(tris[t]);
                Vector3 p0 = yardToSail.MultiplyPoint3x4(verts[tris[t]]);
                Vector3 p1 = yardToSail.MultiplyPoint3x4(verts[tris[t + 1]]);
                Vector3 p2 = yardToSail.MultiplyPoint3x4(verts[tris[t + 2]]);

                if (!islandBounds.TryGetValue(root, out Bounds b))
                {
                    b = new Bounds(p0, Vector3.zero);
                }
                b.Encapsulate(p0);
                b.Encapsulate(p1);
                b.Encapsulate(p2);
                islandBounds[root] = b;

                islandTriCounts.TryGetValue(root, out int c);
                islandTriCounts[root] = c + 1;
            }

            if (islandBounds.Count < 2)
            {
                if (LoggedPrefabs.Add(_sail.prefabIndex))
                {
                    Plugin.Log.LogInfo($"[CollarSplit] Prefab {_sail.prefabIndex} ('{_sail.sailName}') mesh '{src.name}' has only {islandBounds.Count} island(s); nothing to split.");
                }
                return;
            }

            // Find the largest island (the wooden yard spar itself) so we never accidentally classify it as a collar
            int largestRoot = -1;
            float largestExtent = -1f;
            foreach (var kv in islandBounds)
            {
                float maxDim = Mathf.Max(kv.Value.size.x, Mathf.Max(kv.Value.size.y, kv.Value.size.z));
                if (maxDim > largestExtent)
                {
                    largestExtent = maxDim;
                    largestRoot = kv.Key;
                }
            }

            // Only islands that actually wrap around the mast axis (X=0, Y=0) at the yard pivot height (Z≈0)
            // are part of the mast collar/parrel! Yard lashings/bands sit off-axis along the wooden yard and stay on the yard.
            var collarRoots = new HashSet<int>();
            foreach (var kv in islandBounds)
            {
                if (kv.Key == largestRoot) continue;
                Bounds b = kv.Value;
                float maxDim = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
                float centerXY = Mathf.Sqrt(b.center.x * b.center.x + b.center.y * b.center.y);
                bool wrapsMastAxis = b.min.x <= 0.15f && b.max.x >= -0.15f
                    && b.min.y <= 0.15f && b.max.y >= -0.15f;

                if (maxDim < 2.2f && centerXY < 0.45f && Mathf.Abs(b.center.z) < 0.75f && wrapsMastAxis)
                {
                    collarRoots.Add(kv.Key);
                }
            }

            if (collarRoots.Count == 0)
            {
                if (LoggedPrefabs.Add(_sail.prefabIndex))
                {
                    var info = new System.Text.StringBuilder();
                    info.Append($"[CollarSplit] Prefab {_sail.prefabIndex} ('{_sail.sailName}') mesh '{src.name}': {islandBounds.Count} islands, none matched collar criteria:");
                    foreach (var kv in islandBounds)
                    {
                        info.Append($" [tris={islandTriCounts[kv.Key]} center={kv.Value.center} size={kv.Value.size}]");
                    }
                    Plugin.Log.LogInfo(info.ToString());
                }
                return;
            }

            // 3) Build separated sub-meshes (yardOnly + collarOnly), preserving all vertex attributes
            var yardTris = new List<int>(tris.Length);
            var collarTris = new List<int>(tris.Length / 4);

            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int root = Find(tris[t]);
                if (collarRoots.Contains(root))
                {
                    collarTris.Add(tris[t]);
                    collarTris.Add(tris[t + 1]);
                    collarTris.Add(tris[t + 2]);
                }
                else
                {
                    yardTris.Add(tris[t]);
                    yardTris.Add(tris[t + 1]);
                    yardTris.Add(tris[t + 2]);
                }
            }

            if (yardTris.Count == 0 || collarTris.Count == 0) return;

            _originalYardMesh = src;
            _yardMeshTransform = yardTf;
            _yardMeshFilter = yardMf;

            _yardOnlyMesh = CloneMeshWithTriangles(src, yardTris, src.name + "_BL_YardOnly");
            _collarOnlyMesh = CloneMeshWithTriangles(src, collarTris, src.name + "_BL_CollarOnly");

            yardMf.sharedMesh = _yardOnlyMesh;

            // Record neutral transform of yardTf relative to _visualRoot so Shipyard scaling stays synced
            Matrix4x4 visToYard = _visualRoot.worldToLocalMatrix * yardTf.localToWorldMatrix;
            _collarInVisualPos = visToYard.MultiplyPoint3x4(Vector3.zero);
            _collarInVisualRot = Quaternion.Inverse(_visualRoot.rotation) * yardTf.rotation;
            _collarInVisualScale = new Vector3(
                visToYard.GetColumn(0).magnitude,
                visToYard.GetColumn(1).magnitude,
                visToYard.GetColumn(2).magnitude);

            _collarProxyObj = new GameObject("BL_YardCollar");
            _collarProxyObj.layer = yardTf.gameObject.layer;
            _collarProxyObj.transform.SetParent(_sail.transform, false);

            MeshFilter proxyMf = _collarProxyObj.AddComponent<MeshFilter>();
            proxyMf.sharedMesh = _collarOnlyMesh;

            MeshRenderer proxyMr = _collarProxyObj.AddComponent<MeshRenderer>();
            proxyMr.sharedMaterials = yardMr.sharedMaterials;
            proxyMr.shadowCastingMode = yardMr.shadowCastingMode;
            proxyMr.receiveShadows = yardMr.receiveShadows;
            proxyMr.lightProbeUsage = yardMr.lightProbeUsage;

            _isSplit = true;

            if (LoggedPrefabs.Add(_sail.prefabIndex))
            {
                Plugin.Log.LogInfo(
                    $"[CollarSplit] Prefab {_sail.prefabIndex} ('{_sail.sailName}') mesh '{src.name}': " +
                    $"{islandBounds.Count} islands -> separated {collarRoots.Count} collar island(s) ({collarTris.Count / 3} tris), yard={yardTris.Count / 3} tris.");
            }
        }

        public void SyncTransform(Vector3 baseVisualLocalPos, Quaternion baseVisualLocalRot, Quaternion counterTiltRot)
        {
            if (!_isSplit || _collarProxyObj == null || _visualRoot == null) return;

            // Cancel BOTH _visualRoot Y-tilt AND sail.transform ShipyardExpansion tilt so the collar ALWAYS sits
            // strictly horizontal/perpendicular to the real wooden mast!
            Vector3 e = baseVisualLocalRot.eulerAngles;
            Quaternion untiltedVisualRot = Quaternion.Euler(e.x, 0f, e.z);
            Vector3 visScale = _visualRoot.localScale;
            Vector3 neutralPos = baseVisualLocalPos + untiltedVisualRot * Vector3.Scale(visScale, _collarInVisualPos);
            _collarProxyObj.transform.localPosition = counterTiltRot * neutralPos;
            _collarProxyObj.transform.localRotation = counterTiltRot * untiltedVisualRot * _collarInVisualRot;
            _collarProxyObj.transform.localScale = Vector3.Scale(visScale, _collarInVisualScale);
        }

        private static MeshFilter FindYardMeshFilter(Transform visualRoot)
        {
            MeshFilter best = null;
            int bestVerts = 0;

            foreach (MeshFilter mf in visualRoot.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf == null || mf.sharedMesh == null) continue;
                MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || !mr.enabled) continue;

                string lower = mf.name.ToLowerInvariant();
                if (lower.Contains("furled") || lower.Contains("rope_att") || lower.Contains("col") || lower.Contains("wind") || lower.Contains("sail_"))
                {
                    continue;
                }

                // Prefer explicit 'boom' or 'cylinder' spar meshes
                bool isNamedSpar = lower.Contains("boom") || lower.Contains("cylinder") || lower.Contains("yard");
                int vc = mf.sharedMesh.vertexCount;
                if (isNamedSpar && vc > bestVerts)
                {
                    best = mf;
                    bestVerts = vc;
                }
            }

            return best;
        }

        private static Mesh CloneMeshWithTriangles(Mesh src, List<int> keptTris, string newName)
        {
            Mesh m = new Mesh { name = newName };
            m.vertices = src.vertices;
            if (src.normals != null && src.normals.Length == src.vertexCount) m.normals = src.normals;
            if (src.tangents != null && src.tangents.Length == src.vertexCount) m.tangents = src.tangents;
            if (src.uv != null && src.uv.Length == src.vertexCount) m.uv = src.uv;
            if (src.uv2 != null && src.uv2.Length == src.vertexCount) m.uv2 = src.uv2;
            if (src.colors32 != null && src.colors32.Length == src.vertexCount) m.colors32 = src.colors32;
            m.SetTriangles(keptTris, 0, calculateBounds: true);
            return m;
        }

        public void Dispose()
        {
            if (_yardMeshFilter != null && _originalYardMesh != null)
            {
                _yardMeshFilter.sharedMesh = _originalYardMesh;
            }
            if (_collarProxyObj != null)
            {
                UnityEngine.Object.Destroy(_collarProxyObj);
                _collarProxyObj = null;
            }
            if (_yardOnlyMesh != null)
            {
                UnityEngine.Object.Destroy(_yardOnlyMesh);
                _yardOnlyMesh = null;
            }
            if (_collarOnlyMesh != null)
            {
                UnityEngine.Object.Destroy(_collarOnlyMesh);
                _collarOnlyMesh = null;
            }
            _isSplit = false;
        }
    }
}
