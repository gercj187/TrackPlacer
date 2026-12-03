using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TrackPlacer.World
{
	/// <summary>
	/// Weichenhebel (Umstellgewicht) mit anderer Textur: Variante 0 = Original, 1–3 = eigene Skins aus dem Ordner
	/// „textures“ der Mod (lever_skin1.png … lever_skin3.png, optional lever_skin1_n.png als Normal Map).
	/// Das Modell bleibt, nur die Textur des Hebel-Materials wird getauscht.
	/// Welche Renderer zum Hebel gehören, wird über Namen erkannt (Objekt, Mesh oder Material); die Liste aller
	/// Renderer einer Weiche steht einmal je Weichentyp im Log (SwitchMaterials), falls die Namen anzupassen sind.
	/// </summary>
	internal static class LeverSkins
	{
		public const int Count = 3;
		private static readonly string[] Keywords = { "switch_base", "switch_lever", "switch_sign", "lever", "hebel", "weight", "gewicht", "switchstand", "switch_stand", "handle" };
		private static readonly Dictionary<Renderer, Material[]> s_orig = new Dictionary<Renderer, Material[]>();
		private static readonly Dictionary<(Material, int), Material> s_cache = new Dictionary<(Material, int), Material>();

		public static string Label(int skin) => skin <= 0 ? Tr.T("Original", "Original") : Tr.T($"Variante {skin}", $"Variant {skin}");

		private static bool IsLever(Renderer r, Material m)
		{
			bool Has(string? s)
			{
				if (string.IsNullOrEmpty(s)) return false;
				foreach (var k in Keywords) if (s!.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return true;
				return false;
			}
			var mf = r.GetComponent<MeshFilter>();
			return Has(r.gameObject.name) || Has(m != null ? m.name : null) || Has(mf != null && mf.sharedMesh != null ? mf.sharedMesh.name : null);
		}

		/// <summary>Hebel-Skin auf alle Hebel-Renderer der Weichengruppe anwenden (0 = Original wiederherstellen).</summary>
		public static int Apply(Transform group, int skin, string label)
		{
			if (group == null) return 0;
			Texture2D? tex = null, nrm = null;
			if (skin > 0)
			{
				tex = TextureStore.Get($"lever_skin{skin}");
				nrm = TextureStore.Get($"lever_skin{skin}_n", linear: true);
				if (tex == null) { Main.Log($"Weichenhebel {label}: Textur lever_skin{skin}.png fehlt im Ordner textures – bleibt Original"); return 0; }
			}
			int n = 0;
			foreach (var r in group.GetComponentsInChildren<MeshRenderer>(true))
			{
				if (r == null) continue;
				if (!s_orig.TryGetValue(r, out var orig)) orig = r.sharedMaterials;
				var mats = (Material[])orig.Clone();
				bool any = false;
				for (int i = 0; i < mats.Length; i++)
				{
					if (mats[i] == null || !IsLever(r, mats[i])) continue;
					any = true;
					if (tex != null) mats[i] = Skinned(mats[i], skin, tex, nrm);
				}
				if (!any) continue;
				if (tex != null) s_orig[r] = orig; else s_orig.Remove(r);
				r.sharedMaterials = mats;
				n++;
			}
			Main.Log($"Weichenhebel {label}: {Label(skin)} auf {n} Renderer{(n == 0 ? " – kein Hebel erkannt, Renderer-Liste siehe „Renderer im Weichenmodell“" : "")}");
			return n;
		}

		private static Material Skinned(Material src, int skin, Texture2D tex, Texture2D? nrm)
		{
			if (s_cache.TryGetValue((src, skin), out var m) && m != null) return m;
			m = new Material(src) { name = src.name + " [Hebel " + skin + "]" };
			m.mainTexture = tex;
			if (nrm != null && m.HasProperty("_BumpMap")) { m.SetTexture("_BumpMap", nrm); m.EnableKeyword("_NORMALMAP"); }
			s_cache[(src, skin)] = m;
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
