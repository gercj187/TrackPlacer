using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TrackPlacer.World
{
	/// <summary>
	/// Alter einer Weiche (neu/mittel/alt): nur die Schotter-Textur des Weichenmodells tauschen.
	/// Das Weichenmodell (Mesh „ballast“ samt Schienen) bleibt, Shader und UVs bleiben – es werden lediglich die
	/// Texturen (Farbe, Normal Map …) aus dem Schotter-Material des gewählten Gleistyps übernommen.
	/// „wie Vorlage/Original“ (Alter −1) stellt die ursprünglichen Materialien wieder her.
	/// </summary>
	internal static class SwitchMaterials
	{
		private static readonly Dictionary<Renderer, Material[]> s_orig = new Dictionary<Renderer, Material[]>();
		private static readonly Dictionary<(Material, Material), Material> s_cache = new Dictionary<(Material, Material), Material>();
		private static readonly HashSet<string> s_logged = new HashSet<string>();

		/// <summary>Weichengruppe (Prefab-Instanz) einer Junction – wie bei der Vorlagensuche.</summary>
		public static Transform GroupOf(Junction j) => j.transform.parent != null ? j.transform.parent : j.transform;

		private static bool IsBallast(Renderer r, Material m)
		{
			static bool Has(string? s) => s != null && (s.IndexOf("ballast", StringComparison.OrdinalIgnoreCase) >= 0
				|| s.IndexOf("gravel", StringComparison.OrdinalIgnoreCase) >= 0);
			var mf = r.GetComponent<MeshFilter>();
			string? mesh = mf != null && mf.sharedMesh != null ? mf.sharedMesh.name : null;
			return Has(m != null ? m.name : null) || Has(r.gameObject.name) || Has(mesh);
		}

		public static int Apply(Transform group, float age, string label)
		{
			if (group == null) return 0;
			Material? donor = null;
			if (age >= 0f)
			{
				var target = TrackTypes.Resolve("", "", "ballast", age);
				donor = target?.baseType?.baseMaterial;
				if (donor == null) { Main.Log($"Weiche {label}: kein Schotter-Material für Alter {age} gefunden"); return 0; }
			}

			int n = 0;
			var log = s_logged.Add(label) ? new List<string>() : null;
			foreach (var r in group.GetComponentsInChildren<MeshRenderer>(true))
			{
				if (r == null) continue;
				if (!s_orig.TryGetValue(r, out var orig)) orig = r.sharedMaterials;
				if (log != null) log.Add($"  {r.gameObject.name} | Mesh {r.GetComponent<MeshFilter>()?.sharedMesh?.name ?? "-"} | {string.Join(", ", orig.Where(x => x != null).Select(x => x.name))}");

				var mats = (Material[])orig.Clone();
				bool any = false;
				for (int i = 0; i < mats.Length; i++)
				{
					if (mats[i] == null || !IsBallast(r, mats[i])) continue;
					any = true;
					if (donor != null) mats[i] = Retexture(mats[i], donor);
				}
				if (!any) continue;
				if (donor != null) s_orig[r] = orig; else s_orig.Remove(r);
				r.sharedMaterials = mats;
				n++;
			}
			if (log != null) Main.Log($"Weiche {label}: Renderer im Weichenmodell\n" + string.Join("\n", log));
			Main.Log($"Weiche {label}: Schotter-Textur {(donor != null ? "→ " + donor.name : "→ Original")} ({n} Renderer)");
			return n;
		}

		/// <summary>Kopie des Weichen-Materials mit den Texturen des Gleis-Schotters (Shader/UV bleiben).</summary>
		private static Material Retexture(Material src, Material donor)
		{
			if (src == donor) return src;
			if (s_cache.TryGetValue((src, donor), out var cached) && cached != null) return cached;
			var m = new Material(src) { name = src.name + " [TP " + donor.name + "]" };
			int copied = 0;
			foreach (string prop in donor.GetTexturePropertyNames())
			{
				if (!m.HasProperty(prop)) continue;
				var tex = donor.GetTexture(prop);
				if (tex == null) continue;
				m.SetTexture(prop, tex);
				copied++;
			}
			if (m.HasProperty("_Color") && donor.HasProperty("_Color")) m.SetColor("_Color", donor.GetColor("_Color"));
			if (copied == 0) Main.Log($"Weichen-Schotter: {src.name} und {donor.name} haben keine gemeinsamen Textur-Slots");
			s_cache[(src, donor)] = m;
			return m;
		}

		public static void OnWorldUnloaded()
		{
			s_orig.Clear();
			foreach (var m in s_cache.Values) if (m != null) Object.Destroy(m);
			s_cache.Clear();
		}
	}
}
