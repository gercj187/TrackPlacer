using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using TrackPlacer.Data;
using TrackPlacer.Geometry;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TrackPlacer.World
{
	/// <summary>
	/// Viadukt entlang einer eigenen Spline. Grundlage ist EIN Bogenfeld (Models/viaduct_arch.obj, 22,9 m), das aus dem
	/// Kachel-Mesh des Spiels herausgeschnitten wurde (z = Fahrtrichtung, y = 0 Fahrbahnoberkante, Pfeilerfuß −55,9 m).
	/// Pro Brücke werden so viele Felder gesetzt, wie auf die Länge passen (leicht gestreckt, damit sie genau aufgeht),
	/// und jedes Feld wird entlang der Spline gebogen – auch Bögen und Steigungen ergeben eine geschlossene Brücke.
	/// Die Pfeiler reichen bis zum Gelände (unterhalb des Bogenansatzes gestreckt bzw. gestaucht).
	/// Material: das Spielmaterial „bridge_bricks“, sonst Texturen BridgeStone_01d/_01n aus dem Ordner textures.
	/// </summary>
	internal static class BridgeBuilder
	{
		public const string NamePrefix = "[TP] Brücke ";
		/// <summary>Spline = Schienenoberkante, Fahrbahn der Brücke liegt so viel darunter (Schotterbett).</summary>
		public const float DeckBelowSpline = 0.75f;
		/// <summary>Bogenansatz: darunter beginnen die Pfeiler, die bis zum Boden gestreckt werden.</summary>
		private const float PierTop = -14f;
		private const float FieldLength = 22.9f;
		/// <summary>Streckung jedes Feldes an inneren Fugen (Überlappung gegen Haarrisse).</summary>
		private const float FieldOverlap = 1.0018f;

		private sealed class Model
		{
			public Vector3[] v = Array.Empty<Vector3>();
			public Vector2[] uv = Array.Empty<Vector2>();
			public Vector3[] n = Array.Empty<Vector3>();
			public int[] tris = Array.Empty<int>();
			public float bottom;
			/// <summary>Querschnitt an den Feldenden (x/y, konvexe Hülle) – Abschluss am Brückenanfang/-ende.</summary>
			public List<Vector2> capStart = new List<Vector2>(), capEnd = new List<Vector2>();
		}

		/// <summary>Textur-Maßstab der Pfeiler (v = 0,1206 · y, aus dem Modell gemessen) – beim Strecken nachführen.</summary>
		private const float PierVPerMeter = 0.1206f;

		private static List<Vector2> Hull(List<Vector2> p)
		{
			p.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
			if (p.Count < 3) return p;
			var h = new List<Vector2>();
			float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);
			foreach (var q in p) { while (h.Count >= 2 && Cross(h[h.Count - 2], h[h.Count - 1], q) <= 0) h.RemoveAt(h.Count - 1); h.Add(q); }
			int lower = h.Count + 1;
			for (int i = p.Count - 2; i >= 0; i--) { var q = p[i]; while (h.Count >= lower && Cross(h[h.Count - 2], h[h.Count - 1], q) <= 0) h.RemoveAt(h.Count - 1); h.Add(q); }
			h.RemoveAt(h.Count - 1);
			return h;
		}

		internal sealed class BridgeMarker : MonoBehaviour { public string id = ""; }

		private static Model? s_model;
		private static Material? s_material;
		private static readonly Dictionary<string, GameObject> s_built = new Dictionary<string, GameObject>();

		public static IReadOnlyDictionary<string, GameObject> Built => s_built;

		public static void OnWorldUnloaded() { s_built.Clear(); s_retry.Clear(); s_material = null; }

		private static Model? LoadModel()
		{
			if (s_model != null) return s_model;
			try
			{
				string? text = null;
				string file = Path.Combine(Main.Mod.Path, "models", "viaduct_arch.obj");
				if (File.Exists(file)) text = File.ReadAllText(file);
				else
				{
					using var st = typeof(BridgeBuilder).Assembly.GetManifestResourceStream("TrackPlacer.Models.viaduct_arch.obj");
					if (st == null) { Main.Log("Brücke: viaduct_arch.obj nicht eingebettet"); return null; }
					using var r = new StreamReader(st);
					text = r.ReadToEnd();
				}
				var v = new List<Vector3>(); var uv = new List<Vector2>(); var n = new List<Vector3>(); var t = new List<int>();
				var ci = CultureInfo.InvariantCulture;
				foreach (var raw in text.Split('\n'))
				{
					var p = raw.Trim().Split(' ');
					if (p.Length < 3) continue;
					switch (p[0])
					{
						case "v": v.Add(new Vector3(float.Parse(p[1], ci), float.Parse(p[2], ci), float.Parse(p[3], ci))); break;
						case "vt": uv.Add(new Vector2(float.Parse(p[1], ci), float.Parse(p[2], ci))); break;
						case "vn": n.Add(new Vector3(float.Parse(p[1], ci), float.Parse(p[2], ci), float.Parse(p[3], ci))); break;
						case "f": for (int i = 1; i <= 3; i++) t.Add(int.Parse(p[i].Split('/')[0], ci) - 1); break;
					}
				}
				float bottom = 0f, zMin = float.MaxValue, zMax = float.MinValue;
				foreach (var x in v) { bottom = Mathf.Min(bottom, x.y); zMin = Mathf.Min(zMin, x.z); zMax = Mathf.Max(zMax, x.z); }
				var cs = new List<Vector2>(); var ce = new List<Vector2>();
				foreach (var x in v)
				{
					if (Mathf.Abs(x.z - zMin) < 0.02f) cs.Add(new Vector2(x.x, x.y));
					if (Mathf.Abs(x.z - zMax) < 0.02f) ce.Add(new Vector2(x.x, x.y));
				}
				// Nur offene Enden schließen: hat das Modell an einem Ende schon Flächen in der Ebene, dort keinen Deckel
				// (sonst flimmern zwei gleiche Flächen übereinander)
				bool Closed(float zz)
				{
					for (int i = 0; i + 2 < t.Count; i += 3)
						if (Mathf.Abs(v[t[i]].z - zz) < 0.02f && Mathf.Abs(v[t[i + 1]].z - zz) < 0.02f && Mathf.Abs(v[t[i + 2]].z - zz) < 0.02f) return true;
					return false;
				}
				s_model = new Model
				{
					v = v.ToArray(), uv = uv.ToArray(), n = n.ToArray(), tris = t.ToArray(), bottom = bottom,
					capStart = Closed(zMin) ? new List<Vector2>() : Hull(cs),
					capEnd = Closed(zMax) ? new List<Vector2>() : Hull(ce),
				};
				return s_model;
			}
			catch (Exception e) { Main.Log("Brücke: Modell nicht lesbar: " + e.Message); return null; }
		}

		private static Material GetMaterial()
		{
			if (s_material != null) return s_material;
			foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
				if (m != null && m.name.StartsWith("bridge_bricks", StringComparison.OrdinalIgnoreCase)) { s_material = m; break; }
			if (s_material == null)
			{
				var shader = Shader.Find("Standard");
				var mat = new Material(shader) { name = "TP_Bridge" };
				var d = TextureStore.Get("BridgeStone_01d");
				var nrm = TextureStore.Get("BridgeStone_01n", linear: true);
				if (d != null) mat.mainTexture = d; else mat.color = new Color(0.55f, 0.53f, 0.5f);
				if (nrm != null) { mat.SetTexture("_BumpMap", nrm); mat.EnableKeyword("_NORMALMAP"); }
				mat.SetFloat("_Glossiness", 0.1f);
				s_material = mat;
				Main.Log($"Brücke: Spielmaterial bridge_bricks nicht geladen – eigenes Material ({(d != null ? "Textur BridgeStone_01d" : "ohne Textur")})");
			}
			else Main.Log("Brücke: Spielmaterial " + s_material.name);
			return s_material;
		}

		/// <summary>Spline abtasten: Punkte, Tangenten und Bogenlänge (statisch).</summary>
		private static void Sample(List<Anchor> anchors, out List<Vector3> pts, out List<Vector3> tan, out float[] s)
		{
			tan = new List<Vector3>();
			pts = ArcBuilder.Sample(anchors, 0.25f, tan);
			s = new float[pts.Count];
			for (int i = 1; i < pts.Count; i++) s[i] = s[i - 1] + Vector3.Distance(pts[i], pts[i - 1]);
		}

		private static void At(List<Vector3> pts, List<Vector3> tan, float[] s, float d, out Vector3 p, out Vector3 t)
		{
			int hi = Array.BinarySearch(s, d);
			if (hi < 0) hi = ~hi;
			hi = Mathf.Clamp(hi, 1, s.Length - 1);
			int lo = hi - 1;
			float f = s[hi] > s[lo] ? Mathf.Clamp01((d - s[lo]) / (s[hi] - s[lo])) : 0f;
			p = Vector3.Lerp(pts[lo], pts[hi], f);
			t = Vector3.Slerp(tan[lo], tan[hi], f).normalized;
		}

		public static bool Build(PlacedBridge b, out string error)
		{
			error = "";
			if (s_built.TryGetValue(b.id, out var old) && old != null) return true;
			if (!GameAccess.TracksReady || GameAccess.Registry == null) { error = Tr.T("Welt noch nicht bereit", "World not ready yet"); return false; }
			var model = LoadModel();
			if (model == null) { error = Tr.T("Brückenmodell fehlt", "Bridge model missing"); return false; }
			var anchors = b.ToAnchors();
			if (anchors.Count < 2) { error = "zu wenige Punkte"; return false; }
			try
			{
				Sample(anchors, out var pts, out var tan, out var s);
				float L = s[s.Length - 1];
				int fields = Mathf.Max(1, Mathf.RoundToInt(L / FieldLength));
				float stretch = L / (fields * FieldLength);
				Vector3 origin = pts[0];
				var root = new GameObject(NamePrefix + b.id);
				root.SetActive(false);
				root.transform.position = origin + GameAccess.OriginShift;
				root.AddComponent<BridgeMarker>().id = b.id;
				var mat = GetMaterial();
				Vector3 shift = GameAccess.OriginShift;

				// Pfeilerlänge je Feldgrenze (nicht je Feld): benachbarte Felder teilen sich die Pfeilerfläche an der
				// Fuge – sonst klafft dort ein Spalt, wenn die Pfeiler unterschiedlich lang sind.
				float half = FieldLength * 0.5f;
				var seamScale = new float[fields + 1];
				for (int k = 0; k <= fields; k++)
				{
					At(pts, tan, s, Mathf.Clamp(k * FieldLength * stretch, 0f, L), out var sp, out _);
					float depth = GroundDepth(sp + shift, sp.y - DeckBelowSpline, -model.bottom);
					seamScale[k] = Mathf.Max(0.02f, (depth + PierTop) / (-model.bottom + PierTop));
				}

				for (int f = 0; f < fields; f++)
				{
					float center = (f + 0.5f) * FieldLength * stretch;
					var lv3 = new List<Vector3>(model.v);
					var luv = new List<Vector2>(model.uv);
					var lnm = new List<Vector3>(model.n);
					var tris = new List<int>(model.tris);
					// Abschluss (Querschnitt) an Brückenanfang und -ende – im Original stößt dort das Nachbarfeld an
					// Offene Feldenden schließen – bei JEDEM Feld: An der Fuge treffen die Kanten zweier Felder mit
					// unterschiedlicher Punktteilung aufeinander (T-Stöße), durch die Haarrisse sah man den Himmel.
					// Mit dem Deckel dahinter sieht man dort Stein.
					AddCap(model.capStart, -half, -1f, lv3, luv, lnm, tris);
					AddCap(model.capEnd, half, 1f, lv3, luv, lnm, tris);

					var verts = new Vector3[lv3.Count];
					var norms = new Vector3[lv3.Count];
					var uvs = new Vector2[lv3.Count];
					for (int i = 0; i < lv3.Count; i++)
					{
						Vector3 lv = lv3[i];
						float u = Mathf.Clamp01((lv.z + half) / FieldLength);
						float pierScale = Mathf.Lerp(seamScale[f], seamScale[f + 1], u);
						float y = lv.y < PierTop ? PierTop + (lv.y - PierTop) * pierScale : lv.y;
						// Felder minimal überlappen lassen (≈ 2 cm je Fuge), damit kein Spalt entsteht
						float zz = f == 0 && lv.z < 0f || f == fields - 1 && lv.z > 0f ? lv.z * stretch : lv.z * stretch * FieldOverlap;
						At(pts, tan, s, Mathf.Clamp(center + zz, 0f, L), out var p, out var t);
						Vector3 flat = new Vector3(t.x, 0f, t.z).normalized;
						Vector3 right = new Vector3(flat.z, 0f, -flat.x);
						// Fahrbahn folgt der Steigung, Pfeiler bleiben senkrecht
						verts[i] = p - origin + right * lv.x + Vector3.up * (y - DeckBelowSpline);
						Vector3 ln = i < lnm.Count ? lnm[i] : Vector3.up;
						norms[i] = (right * ln.x + Vector3.up * ln.y + flat * ln.z).normalized;
						// Textur beim Strecken mitführen: Steine behalten ihre Größe (v ∝ Höhe)
						Vector2 uv = i < luv.Count ? luv[i] : Vector2.zero;
						uv.y += (y - lv.y) * PierVPerMeter;
						uvs[i] = uv;
					}
					var mesh = new Mesh { name = $"TP_Viadukt_{b.id.Substring(0, 6)}_{f}", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
					mesh.vertices = verts;
					mesh.normals = norms;
					mesh.uv = uvs;
					mesh.triangles = tris.ToArray();
					mesh.RecalculateBounds();
					mesh.RecalculateTangents();

					var part = new GameObject("Feld " + f);
					part.transform.SetParent(root.transform, false);
					part.AddComponent<MeshFilter>().sharedMesh = mesh;
					part.AddComponent<MeshRenderer>().sharedMaterial = mat;
					// Das Original hat nur über der Fahrbahn Kollision – hier das ganze Bauwerk (begehbar, Züge prallen ab)
					part.AddComponent<MeshCollider>().sharedMesh = mesh;
				}
				root.transform.SetParent(GameAccess.Registry.TrackRootParent, true);
				root.SetActive(true);
				s_built[b.id] = root;
				Main.Log($"Brücke {b.id}: {fields} Bogenfeld(er) auf {L:F0} m (Feld {FieldLength * stretch:F1} m)");
				return true;
			}
			catch (Exception e)
			{
				error = e.GetType().Name + ": " + e.Message;
				Main.Log($"Brücke {b.id} fehlgeschlagen: {e}");
				return false;
			}
		}

		/// <summary>Querschnitt als Fläche (Fächer aus der konvexen Hülle), Normale ±z, Textur planar.</summary>
		private static void AddCap(List<Vector2> hull, float z, float dir, List<Vector3> v, List<Vector2> uv, List<Vector3> n, List<int> tris)
		{
			if (hull.Count < 3) return;
			int baseIdx = v.Count;
			foreach (var p in hull)
			{
				v.Add(new Vector3(p.x, p.y, z));
				uv.Add(new Vector2(p.x * PierVPerMeter, p.y * PierVPerMeter));
				n.Add(new Vector3(0f, 0f, dir));
			}
			for (int i = 1; i + 1 < hull.Count; i++)
			{
				int a = baseIdx, b = baseIdx + i, c = baseIdx + i + 1;
				// Vorderseite muss nach außen (dir) zeigen: Kreuzprodukt wie Unitys Normalenberechnung
				Vector3 cr = Vector3.Cross(v[b] - v[a], v[c] - v[a]);
				if (cr.z * dir < 0f) { int tmp = b; b = c; c = tmp; }
				tris.Add(a); tris.Add(b); tris.Add(c);
			}
		}

		/// <summary>Abstand Fahrbahn → Gelände (Strahl nach unten, nur Terrain/Boden). Fallback: volle Pfeilerhöhe.</summary>
		private static float GroundDepth(Vector3 worldPos, float deckStaticY, float fallback)
		{
			var hits = Physics.RaycastAll(new Vector3(worldPos.x, worldPos.y + 2f, worldPos.z), Vector3.down, 300f, ~0, QueryTriggerInteraction.Ignore);
			float best = float.MaxValue;
			foreach (var h in hits)
			{
				if (!(h.collider is TerrainCollider)) continue;
				best = Mathf.Min(best, h.distance);
			}
			if (best == float.MaxValue) return fallback;
			float groundStaticY = worldPos.y + 2f - best - GameAccess.OriginShift.y;
			return Mathf.Max(2f, deckStaticY - groundStaticY + 1.5f); // 1,5 m in den Boden
		}

		public static bool Remove(string id)
		{
			if (s_built.TryGetValue(id, out var go) && go != null)
			{
				foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true)) if (mf.sharedMesh != null) Object.Destroy(mf.sharedMesh);
				Object.Destroy(go);
			}
			s_built.Remove(id);
			return true;
		}

		/// <summary>Fehlende Brücken bauen (vom Läufer aufgerufen).</summary>
		public static void Tick()
		{
			float now = Time.realtimeSinceStartup;
			foreach (var b in LayoutStore.Layout.bridges)
			{
				if (s_built.TryGetValue(b.id, out var go) && go != null) continue;
				if (s_retry.TryGetValue(b.id, out float at) && now < at) continue;
				if (Build(b, out string e)) { s_retry.Remove(b.id); continue; }
				if (!s_retry.ContainsKey(b.id)) Main.Log($"Brücke {b.id}: {e} – neuer Versuch alle 30 s");
				s_retry[b.id] = now + 30f;
			}
		}

		private static readonly Dictionary<string, float> s_retry = new Dictionary<string, float>();

		/// <summary>
		/// Freies Brückenende in der Nähe (zum Einrasten beim Bauen weiterer Brücken): Position = Spline-Ende,
		/// outward zeigt aus der Brücke heraus. So lassen sich Brücken aus mehreren Bögen tangential aneinandersetzen.
		/// </summary>
		public static bool FindEndSnap(Vector3 staticPos, float radius, out TrackEnd end)
		{
			end = default;
			float best = radius * radius;
			bool found = false;
			foreach (var b in LayoutStore.Layout.bridges)
			{
				var an = b.ToAnchors();
				if (an.Count < 2) continue;
				var first = an[0];
				var last = an[an.Count - 1];
				foreach (var (pos, outward) in new[] { (first.position, -first.handle2), (last.position, last.handle2) })
				{
					float d = (pos - staticPos).sqrMagnitude;
					if (d >= best) continue;
					var flat = new Vector2(outward.x, outward.z);
					if (flat.sqrMagnitude < 1e-6f) continue;
					best = d;
					end = new TrackEnd { position = pos, outward = flat.normalized };
					found = true;
				}
			}
			return found;
		}

		/// <summary>Nächste Brücke zu einem Punkt (statisch), für Entfernen.</summary>
		public static PlacedBridge? FindNear(Vector3 staticPos, float radius)
		{
			PlacedBridge? best = null;
			float bestD = radius * radius;
			foreach (var b in LayoutStore.Layout.bridges)
				foreach (var p in ArcBuilder.Sample(b.ToAnchors(), 2f))
				{
					float d = new Vector2(p.x - staticPos.x, p.z - staticPos.z).sqrMagnitude;
					if (d < bestD) { bestD = d; best = b; }
				}
			return best;
		}
	}
}
