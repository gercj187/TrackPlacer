using System.Collections.Generic;
using TrackPlacer.Data;
using TrackPlacer.Geometry;
using UnityEngine;

namespace TrackPlacer.World
{
	/// <summary>
	/// Gelände an Gleise anpassen (Damm oder Einschnitt): unter dem Gleis ein ebenes Planum (Gleishöhe − 0,75 m),
	/// über die Böschungsbreite weicher Übergang ins Original, höchstens „max. Höhe“ auf/ab.
	///
	/// Ablauf wie bei DV-DoubleTrack, mit Zwischenspeicher je Kachel:
	///  • TerrainGrid.TerrainDataLoaded: frisch geladene Höhendaten (= Original). Pro Kachel-Koordinate merken wir uns
	///    das Original EINMAL und berechnen das Ergebnis EINMAL je Gleis-Stand (Signatur). Jedes weitere Laden derselben
	///    Kachel schreibt nur noch das fertige Ergebnis (SetHeights eines Ausschnitts, ~1 ms) – kein Rechnen mehr.
	///  • Der Läufer prüft zusätzlich Darstellungs- und Kollisions-Kopien (DV trennt sie) und bringt sie auf denselben
	///    Stand – ebenfalls nur durch Schreiben des fertigen Ergebnisses.
	///  • Vegetation Studio wird nur nach Änderungen im Editor neu eingelesen, nie beim normalen Nachladen.
	/// </summary>
	internal static class TerrainShaper
	{
		/// <summary>Gleisoberkante über dem Planum (entspricht „Gleishöhe über Boden“ beim Verlegen).</summary>
		public const float TrackAboveGround = 0.75f;
		/// <summary>Böschung höchstens so breit – auch bei großem Höhenunterschied wird nicht weiter aufgeschüttet.</summary>
		public const float MaxSlope = 20f;
		/// <summary>Abstand der Gleispunkte für die Berechnung (m).</summary>
		private const float SegmentLength = 3f;

		private sealed class Line
		{
			public List<Vector3> pts = new List<Vector3>(); // statisch
			public float width, slope, maxHeight;
			public Rect bounds;                             // statisch x/z, inkl. Breite + Böschung
		}

		/// <summary>Zustand einer Kachel (Koordinate), unabhängig davon, wie viele TerrainData-Kopien es gibt.</summary>
		private sealed class Tile
		{
			public Vector3 origin, size;   // statisch
			public int res;
			public float[,]? orig;         // Originalhöhen (vom ersten frischen Laden)
			public int sig = int.MinValue; // Gleis-Stand, für den result gilt
			public float[,]? result;       // fertige Höhen im Ausschnitt rect
			public RectInt rect;
			public RectInt touched;        // alles, was je geändert wurde (zum Zurücksetzen)
			public bool hasTouched;
			public string name = "";
		}

		private static readonly Dictionary<Vector2Int, Tile> s_tiles = new Dictionary<Vector2Int, Tile>();
		/// <summary>Welche TerrainData-Instanz hat welchen Stand bekommen (Kachel + Signatur).</summary>
		private static readonly Dictionary<TerrainData, (Vector2Int key, int sig)> s_applied = new Dictionary<TerrainData, (Vector2Int, int)>();
		private static int s_gen;
		private static float s_next;
		private static bool s_loggedNone, s_hooked, s_readyMarked, s_vegOnApply;
		private static List<Line>? s_lines;
		private static int s_linesGen = -1;
		private static Bounds? s_vegPending;
		private static TerrainCollider[]? s_colliders;
		private static float s_collidersAt;
		private static int s_terrainCount;
		private static readonly HashSet<string> s_diagnosed = new HashSet<string>();
		private static Vector3? s_lastProbe;

		/// <summary>Nach Änderungen an markierten Gleisen/Weichen (Editor) – alle Kacheln werden neu berechnet.</summary>
		public static void MarkDirty() => MarkDirty(true);

		private static void MarkDirty(bool vegetation)
		{
			s_gen++;
			s_next = 0f;
			if (vegetation) { s_vegOnApply = true; s_cacheDirty = true; }
		}

		public static void OnWorldUnloaded()
		{
			foreach (var kv in s_applied)
			{
				if (kv.Key == null || !s_tiles.TryGetValue(kv.Value.key, out var t) || t.orig == null || !t.hasTouched) continue;
				try { kv.Key.SetHeights(t.touched.x, t.touched.y, Cut(t.orig, t.touched)); } catch { /* Kachel schon weg */ }
			}
			s_applied.Clear();
			s_tiles.Clear();
			s_gen++;
			s_readyMarked = false;
			s_vegPending = null;
		}

		private static float[,] Cut(float[,] src, RectInt r)
		{
			var b = new float[r.height, r.width];
			for (int j = 0; j < r.height; j++)
				for (int i = 0; i < r.width; i++) b[j, i] = src[r.y + j, r.x + i];
			return b;
		}

		private static int Signature(List<Line> hit)
		{
			unchecked
			{
				int h = 17 + hit.Count;
				foreach (var l in hit)
				{
					h = h * 31 + l.pts.Count;
					h = h * 31 + l.pts[0].GetHashCode();
					h = h * 31 + l.pts[l.pts.Count - 1].GetHashCode();
					h = h * 31 + l.pts[l.pts.Count / 2].GetHashCode();
					h = h * 31 + l.width.GetHashCode();
					h = h * 31 + l.slope.GetHashCode();
					h = h * 31 + l.maxHeight.GetHashCode();
				}
				return h;
			}
		}

		private static bool AnyMarked()
		{
			foreach (var t in LayoutStore.Layout.tracks) if (t.terrain) return true;
			foreach (var e in LayoutStore.Layout.vanillaTrackEdits) if (e.terrain) return true;
			foreach (var e in LayoutStore.Layout.switches) if (e.terrain) return true;
			foreach (var e in LayoutStore.Layout.vanillaSwitchEdits) if (e.terrain) return true;
			return false;
		}

		private static List<Line> CollectLines()
		{
			var lines = new List<Line>();
			foreach (var t in LayoutStore.Layout.tracks)
			{
				if (!t.terrain || t.anchors.Count < 2) continue;
				Add(lines, ArcBuilder.Sample(t.ToAnchors(), SegmentLength), t.terrainWidth, t.terrainSlope, t.terrainMaxHeight);
			}
			foreach (var e in LayoutStore.Layout.vanillaTrackEdits)
			{
				if (!e.terrain) continue;
				AddRail(lines, VanillaRemover.Find(e.name, e.Mid), e.terrainWidth, e.terrainSlope, e.terrainMaxHeight);
			}
			// Weichen: beide Weichengleise
			foreach (var sw in LayoutStore.Layout.switches)
			{
				if (!sw.terrain || !JunctionBuilder.Built.TryGetValue(sw.id, out var bs) || bs == null) continue;
				AddRail(lines, bs.through, sw.terrainWidth, sw.terrainSlope, sw.terrainMaxHeight);
				AddRail(lines, bs.diverge, sw.terrainWidth, sw.terrainSlope, sw.terrainMaxHeight);
			}
			foreach (var e in LayoutStore.Layout.vanillaSwitchEdits)
			{
				if (!e.terrain) continue;
				var w = VanillaSwitchEditor.Of(VanillaRemover.Find(e.throughName, e.Mid));
				if (w == null) continue;
				AddRail(lines, w.through, e.terrainWidth, e.terrainSlope, e.terrainMaxHeight);
				AddRail(lines, w.diverge, e.terrainWidth, e.terrainSlope, e.terrainMaxHeight);
			}
			return lines;
		}

		/// <summary>Gebautes Gleis über sein Punkt-Set (liegt bereits in statischen Koordinaten).</summary>
		private static void AddRail(List<Line> lines, RailTrack? track, float width, float slope, float maxHeight = 8f)
		{
			var ps = track != null ? track.GetKinkedPointSet() : null;
			if (ps?.points == null || ps.points.Length < 2) return;
			// etwa alle SegmentLength Meter ein Punkt (feiner bringt bei 1 m Höhenkarte nichts, kostet aber viel)
			var pts = new List<Vector3>();
			Vector3 last = (Vector3)ps.points[0].position;
			pts.Add(last);
			for (int i = 1; i < ps.points.Length - 1; i++)
			{
				Vector3 p = (Vector3)ps.points[i].position;
				if ((p - last).sqrMagnitude < SegmentLength * SegmentLength) continue;
				pts.Add(p); last = p;
			}
			pts.Add((Vector3)ps.points[ps.points.Length - 1].position);
			Add(lines, pts, width, slope, maxHeight);
		}

		private static void Add(List<Line> lines, List<Vector3> pts, float width, float slope, float maxHeight)
		{
			if (pts.Count < 2) return;
			var l = new Line { pts = pts, width = Mathf.Clamp(width, 0.5f, 15f), slope = Mathf.Clamp(slope, 0.5f, MaxSlope), maxHeight = Mathf.Max(0.5f, maxHeight) };
			float r = l.width + l.slope;
			float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
			foreach (var p in pts) { minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x); minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z); }
			l.bounds = Rect.MinMaxRect(minX - r, minZ - r, maxX + r, maxZ + r);
			lines.Add(l);
		}

		private static List<Line> Lines()
		{
			if (s_lines == null || s_linesGen != s_gen) { s_lines = CollectLines(); s_linesGen = s_gen; }
			return s_lines;
		}

		private static Vector2Int KeyOf(Vector3 originStatic, Vector3 size) =>
			new Vector2Int(Mathf.RoundToInt(originStatic.x / Mathf.Max(1f, size.x)), Mathf.RoundToInt(originStatic.z / Mathf.Max(1f, size.z)));

		private static Tile TileFor(Vector3 originStatic, TerrainData td, string name)
		{
			var key = KeyOf(originStatic, td.size);
			if (!s_tiles.TryGetValue(key, out var t))
				s_tiles[key] = t = new Tile { origin = originStatic, size = td.size, res = td.heightmapResolution, name = name };
			return t;
		}

		// ------------------------------------------------------------------
		// Sofort beim Laden einer Kachel
		// ------------------------------------------------------------------

		public static void Hook()
		{
			if (s_hooked) return;
			s_hooked = true;
			try
			{
				DV.TerrainSystem.TerrainGrid.TerrainDataLoaded += OnTerrainDataLoaded;
				Main.Log("Gelände: an TerrainGrid.TerrainDataLoaded angehängt");
			}
			catch (System.Exception e) { Main.Log("Gelände: TerrainGrid nicht verfügbar – nur verzögerte Anpassung: " + e.Message); }
		}

		private static void OnTerrainDataLoaded(TerrainData data, Vector2Int coord)
		{
			try
			{
				var grid = DV.TerrainSystem.TerrainGrid.Instance;
				if (data == null || grid == null) return;
				Vector3 origin = grid.ToWorldPosition(coord) - GameAccess.OriginShift;
				if (UseFileCache)
				{
					// Play: fertige Höhen aus terrain.bin der Szene einsetzen – keine Berechnung
					if (!ApplyCached(data, KeyOf(origin, data.size))) return;
					data.SyncHeightmap();
					var tf = grid.GetLoadedTerrainAt(coord);
					var tcf = tf != null ? tf.GetComponent<TerrainCollider>() : null;
					if (tcf != null && tcf.terrainData != data) tcf.terrainData = data;
					return;
				}
				if (!AnyMarked()) return;
				var tile = TileFor(origin, data, $"Kachel {coord}");
				var sw = System.Diagnostics.Stopwatch.StartNew();
				bool computed = Prepare(tile, data, Lines());
				if (!ApplyTo(data, tile)) return;
				data.SyncHeightmap();
				var t = grid.GetLoadedTerrainAt(coord);
				var tc = t != null ? t.GetComponent<TerrainCollider>() : null;
				if (tc != null && tc.terrainData != data) tc.terrainData = data;
				if (sw.ElapsedMilliseconds > 15) Main.Log($"Gelände {tile.name} beim Laden: {sw.ElapsedMilliseconds} ms{(computed ? " (erstmals berechnet)" : "")}");
			}
			catch (System.Exception e) { Main.Log($"Gelände beim Laden ({coord}): {e.Message}"); }
		}

		// ------------------------------------------------------------------
		// Läufer: Darstellungs-/Kollisionskopien nachziehen, Änderungen aus dem Editor übernehmen
		// ------------------------------------------------------------------

		public static void Tick()
		{
			if (Time.realtimeSinceStartup < s_next) return;
			s_next = Time.realtimeSinceStartup + 1f;
			if (!GameAccess.TracksReady) return;
			if (!s_readyMarked && LoadOrder.Objects) { s_readyMarked = true; MarkDirty(false); }

			var terrains = Terrain.activeTerrains;
			if (terrains == null || terrains.Length == 0)
			{
				if (!s_loggedNone && AnyMarked()) { s_loggedNone = true; Main.Log("Gelände anpassen: keine Unity-Terrains aktiv gefunden"); }
				return;
			}
			if (!UseFileCache && !AnyMarked() && s_tiles.Count == 0) return;

			var dead = new List<TerrainData>();
			foreach (var k in s_applied.Keys) if (k == null) dead.Add(k!);
			foreach (var k in dead) s_applied.Remove(k);

			if (s_colliders == null || Time.realtimeSinceStartup > s_collidersAt || terrains.Length != s_terrainCount)
			{
				s_colliders = Object.FindObjectsOfType<TerrainCollider>();
				s_collidersAt = Time.realtimeSinceStartup + 10f;
				s_terrainCount = terrains.Length;
			}
			var targets = new List<(Transform tr, string name, TerrainData td, Terrain? terrain, TerrainCollider? collider)>();
			var seen = new HashSet<TerrainData>();
			foreach (var terrain in terrains)
				if (terrain != null && terrain.terrainData != null && seen.Add(terrain.terrainData))
					targets.Add((terrain.transform, terrain.name, terrain.terrainData, terrain, null));
			foreach (var tc in s_colliders)
				if (tc != null && tc.terrainData != null && seen.Add(tc.terrainData))
					targets.Add((tc.transform, tc.name, tc.terrainData, null, tc));

			if (UseFileCache)
			{
				foreach (var (tr, name, td, terrain, collider) in targets)
					if (ApplyCached(td, KeyOf(tr.position - GameAccess.OriginShift, td.size)) && terrain != null) terrain.Flush();
				return;
			}

			var lines = Lines();
			foreach (var (tr, name, td, terrain, collider) in targets)
			{
				var tile = TileFor(tr.position - GameAccess.OriginShift, td, name);
				var sw = System.Diagnostics.Stopwatch.StartNew();
				bool computed = Prepare(tile, td, lines);
				bool wrote = ApplyTo(td, tile);
				if (wrote)
				{
					if (terrain != null) terrain.Flush();
					if (collider != null) LogDiagnosis(name);
					if (s_vegOnApply && collider == null && tile.hasTouched) AddVeg(tile);
				}
				if (sw.ElapsedMilliseconds > 15) Main.Log($"Gelände {name}: {sw.ElapsedMilliseconds} ms{(computed ? " (berechnet)" : "")}");
				// Rechnen ist teuer: höchstens eine Berechnung je Aufruf, Rest im nächsten Frame-Takt
				if (computed) { s_next = Time.realtimeSinceStartup + 0.2f; return; }
			}
			// alles auf Stand: Vegetation EINMAL neu einlesen – nur nach Editor-Änderungen
			if (s_vegOnApply)
			{
				s_vegOnApply = false;
				if (s_vegPending.HasValue) { var b = s_vegPending.Value; s_vegPending = null; VegetationBuilder.TerrainChanged(b); }
			}
		}

		private static void AddVeg(Tile t)
		{
			float dx = t.size.x / (t.res - 1), dz = t.size.z / (t.res - 1);
			var r = t.touched;
			var b = new Bounds(new Vector3(t.origin.x + (r.x + r.width * 0.5f) * dx, 0f, t.origin.z + (r.y + r.height * 0.5f) * dz), new Vector3(r.width * dx + 4f, 1f, r.height * dz + 4f));
			if (s_vegPending.HasValue) { var u = s_vegPending.Value; u.Encapsulate(b); s_vegPending = u; } else s_vegPending = b;
		}

		/// <summary>Fertige Höhen dieser Kachel in die TerrainData schreiben, falls sie den Stand noch nicht hat.</summary>
		private static bool ApplyTo(TerrainData td, Tile tile)
		{
			var key = KeyOf(tile.origin, tile.size);
			if (s_applied.TryGetValue(td, out var a) && a.key == key && a.sig == tile.sig) return false;
			s_applied[td] = (key, tile.sig);
			if (tile.result == null || td.heightmapResolution != tile.res) return false;
			td.SetHeights(tile.rect.x, tile.rect.y, tile.result);
			return true;
		}

		/// <summary>Ergebnis für den aktuellen Gleis-Stand berechnen (nur wenn sich die Signatur geändert hat).</summary>
		private static bool Prepare(Tile tile, TerrainData td, List<Line> lines)
		{
			int res = tile.res;
			Vector3 size = tile.size, origin = tile.origin;
			float dx = size.x / (res - 1), dz = size.z / (res - 1);
			var area = Rect.MinMaxRect(origin.x, origin.z, origin.x + size.x, origin.z + size.z);

			var hit = new List<Line>();
			int x0 = int.MaxValue, z0 = int.MaxValue, x1 = int.MinValue, z1 = int.MinValue;
			foreach (var l in lines)
			{
				if (!l.bounds.Overlaps(area)) continue;
				hit.Add(l);
				x0 = Mathf.Min(x0, Mathf.FloorToInt((l.bounds.xMin - origin.x) / dx));
				z0 = Mathf.Min(z0, Mathf.FloorToInt((l.bounds.yMin - origin.z) / dz));
				x1 = Mathf.Max(x1, Mathf.CeilToInt((l.bounds.xMax - origin.x) / dx));
				z1 = Mathf.Max(z1, Mathf.CeilToInt((l.bounds.yMax - origin.z) / dz));
			}
			int sig = Signature(hit);
			if (sig == tile.sig) return false;
			tile.sig = sig;
			if (hit.Count == 0 && !tile.hasTouched) { tile.result = null; return false; } // nichts zu tun, Original nicht lesen
			if (tile.orig == null)
			{
				if (td.heightmapResolution != res) { tile.result = null; return false; }
				tile.orig = td.GetHeights(0, 0, res, res);
			}

			RectInt rect = tile.hasTouched ? tile.touched : new RectInt(0, 0, 0, 0);
			if (hit.Count > 0)
			{
				int cx0 = Mathf.Clamp(x0, 0, res - 1), cz0 = Mathf.Clamp(z0, 0, res - 1);
				int cx1 = Mathf.Clamp(x1, 0, res - 1), cz1 = Mathf.Clamp(z1, 0, res - 1);
				var hr = new RectInt(cx0, cz0, cx1 - cx0 + 1, cz1 - cz0 + 1);
				if (tile.hasTouched)
				{
					int ax = Mathf.Min(hr.x, rect.x), az = Mathf.Min(hr.y, rect.y);
					int bx = Mathf.Max(hr.xMax, rect.xMax), bz = Mathf.Max(hr.yMax, rect.yMax);
					rect = new RectInt(ax, az, bx - ax, bz - az);
				}
				else rect = hr;
			}
			if (rect.width <= 0 || rect.height <= 0) { tile.result = null; return false; }

			int w = rect.width, h = rect.height;
			var buf = new float[h, w];
			var best = new float[h, w];
			var target = new float[h, w];
			var inner = new float[h, w];
			var outer = new float[h, w];
			var limit = new float[h, w];
			var orig = tile.orig;
			for (int j = 0; j < h; j++)
				for (int i = 0; i < w; i++) { buf[j, i] = orig[rect.y + j, rect.x + i]; best[j, i] = float.MaxValue; }

			foreach (var l in hit)
			{
				float r = l.width + l.slope;
				for (int s = 0; s + 1 < l.pts.Count; s++)
				{
					Vector3 a = l.pts[s], b = l.pts[s + 1];
					int ia = Mathf.FloorToInt((Mathf.Min(a.x, b.x) - r - origin.x) / dx) - rect.x;
					int ib = Mathf.CeilToInt((Mathf.Max(a.x, b.x) + r - origin.x) / dx) - rect.x;
					int ja = Mathf.FloorToInt((Mathf.Min(a.z, b.z) - r - origin.z) / dz) - rect.y;
					int jb = Mathf.CeilToInt((Mathf.Max(a.z, b.z) + r - origin.z) / dz) - rect.y;
					ia = Mathf.Max(ia, 0); ja = Mathf.Max(ja, 0); ib = Mathf.Min(ib, w - 1); jb = Mathf.Min(jb, h - 1);
					float ax = a.x, az = a.z, abx = b.x - a.x, abz = b.z - a.z;
					float len2 = Mathf.Max(1e-6f, abx * abx + abz * abz);
					float r2 = r * r;
					for (int j = ja; j <= jb; j++)
					{
						float apz = origin.z + (rect.y + j) * dz - az;
						for (int i = ia; i <= ib; i++)
						{
							float apx = origin.x + (rect.x + i) * dx - ax;
							float t = (apx * abx + apz * abz) / len2;
							t = t < 0f ? 0f : t > 1f ? 1f : t;
							float ex = apx - abx * t, ez = apz - abz * t;
							float d2 = ex * ex + ez * ez;
							if (d2 > r2 || d2 >= best[j, i]) continue;
							best[j, i] = d2;
							target[j, i] = (a.y + (b.y - a.y) * t - TrackAboveGround - origin.y) / size.y;
							inner[j, i] = l.width;
							outer[j, i] = l.slope;
							limit[j, i] = l.maxHeight;
						}
					}
				}
			}

			int changed = 0;
			float maxDiff = 0f;
			for (int j = 0; j < h; j++)
				for (int i = 0; i < w; i++)
				{
					if (best[j, i] == float.MaxValue) continue;
					float d = Mathf.Sqrt(best[j, i]);
					float f = d <= inner[j, i] ? 0f : Mathf.Clamp01((d - inner[j, i]) / outer[j, i]);
					f = f * f * (3f - 2f * f);
					float old = buf[j, i];
					float need = Mathf.Abs(target[j, i] - old) * size.y;
					float lim = limit[j, i];
					float g = 1f - Mathf.Clamp01((need - lim) / (lim * 0.25f + 0.5f));
					g = g * g * (3f - 2f * g);
					buf[j, i] = Mathf.Clamp01(Mathf.Lerp(old, Mathf.Lerp(target[j, i], old, f), g));
					changed++;
					float diff = Mathf.Abs(buf[j, i] - old) * size.y;
					if (diff > maxDiff && d <= inner[j, i])
					{
						maxDiff = diff;
						s_lastProbe = new Vector3(origin.x + (rect.x + i) * dx, origin.y + buf[j, i] * size.y, origin.z + (rect.y + j) * dz);
					}
				}
			tile.result = buf;
			tile.rect = rect;
			tile.touched = rect;
			tile.hasTouched = true;
			Main.Log($"Gelände berechnet: {tile.name} – {hit.Count} Linie(n), {changed} Höhenpunkte, max. {maxDiff:F2} m");
			return true;
		}

		/// <summary>Einmal pro Kollisions-Kachel: trifft ein Strahl über einem geänderten Punkt jetzt die neue Höhe?</summary>
		private static void LogDiagnosis(string name)
		{
			if (!s_diagnosed.Add(name) || s_lastProbe == null) return;
			Vector3 p = s_lastProbe.Value + GameAccess.OriginShift;
			string hit = "nichts";
			if (Physics.Raycast(p + Vector3.up * 60f, Vector3.down, out var h, 200f, ~0, QueryTriggerInteraction.Ignore))
				hit = $"{h.collider.GetType().Name} '{h.collider.name}' bei y={h.point.y - GameAccess.OriginShift.y:F2} (Soll {s_lastProbe.Value.y:F2})";
			Main.Log($"Gelände-Kollision {name}: Strahl trifft {hit}");
		}
	
		// ==================================================================
		// Gelände-Datei (wie placed_tracks.json, nur fürs Gelände): Der Editor berechnet EINMAL weltweit alle
		// betroffenen Kacheln und schreibt nur die geänderten Höhenpunkte nach terrain.bin. Die Szene enthält die
		// Datei; TrackPlacerPlay liest sie beim Start EINMAL und setzt beim Laden einer Kachel nur noch Werte ein.
		// ==================================================================

		public const string CacheFileName = "terrain.bin";
		private const int FileMagic = 0x43545054; // "TPTC"
		private const int FileSig = -12345;       // Stand „aus Datei“ in s_applied

		private sealed class CachedTile
		{
			public int res;
			public RectInt rect;
			public readonly List<(int x, int z, float h)> cells = new List<(int, int, float)>();
		}

		private static readonly Dictionary<Vector2Int, CachedTile> s_file = new Dictionary<Vector2Int, CachedTile>();
		private static bool s_cacheDirty;

		public static bool UseFileCache => s_file.Count > 0;

		/// <summary>Play: Gelände-Datei einer Szene laden (mehrere Szenen werden zusammengeführt).</summary>
		public static int LoadFileCache(string path)
		{
			if (!System.IO.File.Exists(path)) return 0;
			try
			{
				using var br = new System.IO.BinaryReader(System.IO.File.OpenRead(path));
				if (br.ReadInt32() != FileMagic) { Main.Log($"Gelände-Datei {path}: falsches Format"); return 0; }
				br.ReadInt32(); // Version
				int tiles = br.ReadInt32();
				int cells = 0;
				for (int k = 0; k < tiles; k++)
				{
					var key = new Vector2Int(br.ReadInt32(), br.ReadInt32());
					int res = br.ReadInt32();
					int n = br.ReadInt32();
					if (!s_file.TryGetValue(key, out var c)) s_file[key] = c = new CachedTile { res = res };
					int x0 = int.MaxValue, z0 = int.MaxValue, x1 = int.MinValue, z1 = int.MinValue;
					if (c.cells.Count > 0) { x0 = c.rect.xMin; z0 = c.rect.yMin; x1 = c.rect.xMax - 1; z1 = c.rect.yMax - 1; }
					for (int i = 0; i < n; i++)
					{
						int x = br.ReadUInt16(), z = br.ReadUInt16();
						float h = br.ReadSingle();
						c.cells.Add((x, z, h));
						x0 = Mathf.Min(x0, x); z0 = Mathf.Min(z0, z); x1 = Mathf.Max(x1, x); z1 = Mathf.Max(z1, z);
					}
					if (c.cells.Count > 0) c.rect = new RectInt(x0, z0, x1 - x0 + 1, z1 - z0 + 1);
					cells += n;
				}
				Main.Log($"Gelände-Datei geladen: {path} – {tiles} Kachel(n), {cells} Höhenpunkte");
				return tiles;
			}
			catch (System.Exception e) { Main.Log($"Gelände-Datei {path} unlesbar: {e.Message}"); return 0; }
		}

		private static bool ApplyCached(TerrainData td, Vector2Int key)
		{
			if (!s_file.TryGetValue(key, out var c) || c.cells.Count == 0 || td.heightmapResolution != c.res) return false;
			if (s_applied.TryGetValue(td, out var a) && a.key == key && a.sig == FileSig) return false;
			s_applied[td] = (key, FileSig);
			var h = td.GetHeights(c.rect.x, c.rect.y, c.rect.width, c.rect.height);
			foreach (var (x, z, v) in c.cells) h[z - c.rect.y, x - c.rect.x] = v;
			td.SetHeights(c.rect.x, c.rect.y, h);
			return true;
		}

		/// <summary>Editor: Muss die Gelände-Datei neu berechnet werden?</summary>
		public static bool CacheOutdated(string cacheFile)
		{
			if (!AnyMarked()) return false;
			if (s_cacheDirty || !System.IO.File.Exists(cacheFile)) return true;
			return System.IO.File.GetLastWriteTimeUtc(cacheFile) < System.IO.File.GetLastWriteTimeUtc(LayoutStore.FilePath);
		}

		public static bool Precomputing { get; private set; }
		public static string PrecomputeStatus { get; private set; } = "";

		/// <summary>Editor: alle Kacheln mit markierten Gleisen/Weichen laden, berechnen und terrain.bin schreiben.</summary>
		public static bool StartPrecompute(string outFile, System.Action<bool, string>? done)
		{
			var grid = DV.TerrainSystem.TerrainGrid.Instance;
			if (grid == null || !GameAccess.TracksReady) { done?.Invoke(false, Tr.T("Welt nicht geladen", "World not loaded")); return false; }
			if (Precomputing) return false;
			grid.StartCoroutine(PrecomputeRoutine(grid, outFile, done));
			return true;
		}

		private static object? Member(object o, string name)
		{
			var t = o.GetType();
			const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
			return t.GetField(name, F)?.GetValue(o) ?? t.GetProperty(name, F)?.GetValue(o);
		}

		private static System.Collections.IEnumerator PrecomputeRoutine(DV.TerrainSystem.TerrainGrid grid, string outFile, System.Action<bool, string>? done)
		{
			Precomputing = true;
			PrecomputeStatus = Tr.T("Gelände: suche Kacheln …", "Terrain: finding tiles …");
			var lines = Lines();
			var cells = grid.GetType().GetField("grid", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.GetValue(grid) as System.Array;
			if (cells == null) { Precomputing = false; done?.Invoke(false, "TerrainGrid.grid nicht gefunden"); yield break; }
			float tile = grid.TerrainSizeInWorld;
			var todo = new List<(object cell, Vector2Int coord, Vector2Int key)>();
			foreach (var cell in cells)
			{
				if (cell == null || !(Member(cell, "coord") is Vector2Int coord)) continue;
				Vector3 origin = grid.ToWorldPosition(coord) - GameAccess.OriginShift;
				var area = Rect.MinMaxRect(origin.x, origin.z, origin.x + tile, origin.z + tile);
				bool any = false;
				foreach (var l in lines) if (l.bounds.Overlaps(area)) { any = true; break; }
				if (any) todo.Add((cell, coord, KeyOf(origin, new Vector3(tile, 0f, tile))));
			}
			Main.Log($"Gelände weltweit: {todo.Count} Kachel(n) betroffen");

			var loadM = new System.Func<object, string, System.Reflection.MethodInfo?>((o, n) => o.GetType().GetMethod(n, System.Type.EmptyTypes));
			int done2 = 0;
			foreach (var (cell, coord, key) in todo)
			{
				done2++;
				PrecomputeStatus = Tr.T($"Gelände: Kachel {done2}/{todo.Count}", $"Terrain: tile {done2}/{todo.Count}");
				if (s_tiles.TryGetValue(key, out var ready) && ready.sig != int.MinValue && s_linesGen == s_gen) continue;
				bool wasLoaded = grid.GetLoadedTerrainAt(coord) != null;
				if (!wasLoaded) { try { loadM(cell, "Load")?.Invoke(cell, null); } catch (System.Exception e) { Main.Log($"Kachel {coord} laden: {e.Message}"); } }
				float until = Time.realtimeSinceStartup + 20f;
				while (Time.realtimeSinceStartup < until && !(s_tiles.TryGetValue(key, out var tt) && tt.sig != int.MinValue)) yield return null;
				if (!wasLoaded) { try { loadM(cell, "Unload")?.Invoke(cell, null); } catch { /* egal */ } }
				yield return null;
			}

			// nur geänderte Höhenpunkte schreiben
			int tilesOut = 0, cellsOut = 0;
			try
			{
				string tmp = outFile + ".tmp";
				using (var bw = new System.IO.BinaryWriter(System.IO.File.Create(tmp)))
				{
					bw.Write(FileMagic); bw.Write(1);
					var entries = new List<(Vector2Int key, Tile t, List<(int, int, float)> cells)>();
					foreach (var kv in s_tiles)
					{
						var t = kv.Value;
						if (t.result == null || t.orig == null) continue;
						var list = new List<(int, int, float)>();
						for (int j = 0; j < t.rect.height; j++)
							for (int i = 0; i < t.rect.width; i++)
							{
								float v = t.result[j, i];
								if (Mathf.Abs(v - t.orig[t.rect.y + j, t.rect.x + i]) > 1e-7f) list.Add((t.rect.x + i, t.rect.y + j, v));
							}
						if (list.Count > 0) entries.Add((kv.Key, t, list));
					}
					bw.Write(entries.Count);
					foreach (var (key, t, list) in entries)
					{
						bw.Write(key.x); bw.Write(key.y); bw.Write(t.res); bw.Write(list.Count);
						foreach (var (x, z, h) in list) { bw.Write((ushort)x); bw.Write((ushort)z); bw.Write(h); }
						tilesOut++; cellsOut += list.Count;
					}
				}
				if (System.IO.File.Exists(outFile)) System.IO.File.Delete(outFile);
				System.IO.File.Move(tmp, outFile);
				s_cacheDirty = false;
			}
			catch (System.Exception e) { Precomputing = false; done?.Invoke(false, e.Message); yield break; }
			Precomputing = false;
			PrecomputeStatus = Tr.T($"Gelände-Datei geschrieben: {tilesOut} Kachel(n), {cellsOut} Höhenpunkte", $"Terrain file written: {tilesOut} tile(s), {cellsOut} height points");
			Main.Log(PrecomputeStatus + " → " + outFile);
			done?.Invoke(true, PrecomputeStatus);
		}
	}
}
