using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TrackPlacer.Data;
using TrackPlacer.World;

namespace TrackPlacer.Multiplayer
{
	/// <summary>
	/// Schnittstelle zur optionalen <c>&lt;Mod&gt;.Multiplayer.dll</c>. Nur einfache Typen, damit diese Haupt-DLL
	/// keinerlei Abhängigkeit zur MultiplayerAPI hat (sonst lädt UMM die Mod ohne Multiplayer nicht).
	/// </summary>
	public interface IMpBridge
	{
		void Init(string modId, bool registerCompatibility);
		bool IsClientOnly();
		/// <summary>Eigene Weiche wurde lokal umgestellt (Host: an alle, Client: an den Host).</summary>
		void SendSwitch(string switchId, int branch);
	}

	/// <summary>Aufrufe aus der Multiplayer-DLL zurück in die Mod. Die Logik bleibt hier.</summary>
	public static class MpHooks
	{
		private static string? s_fingerprint;

		/// <summary>
		/// Kennung des geladenen Gleisplans: Mod-Version + Prüfsumme der Daten (ohne Weichenstellungen).
		/// Gleich bei gleichen Szenen, egal in welcher Reihenfolge die Spieler beitreten.
		/// </summary>
		public static string Fingerprint()
		{
			try
			{
				var tok = JToken.FromObject(LayoutStore.Layout);
				foreach (var t in tok.SelectTokens("$..selectedBranch").ToList())
					t.Parent?.Remove();
				byte[] hash;
				using (var sha = SHA1.Create())
					hash = sha.ComputeHash(Encoding.UTF8.GetBytes(tok.ToString(Formatting.None)));
				var sb = new StringBuilder();
				for (int i = 0; i < 6; i++) sb.Append(hash[i].ToString("x2"));
				s_fingerprint = (Main.Mod?.Info?.Version ?? "?") + "#" + sb;
			}
			catch (Exception e)
			{
				Main.Log("MP: Prüfsumme des Gleisplans fehlgeschlagen: " + e.Message);
				s_fingerprint ??= (Main.Mod?.Info?.Version ?? "?") + "#?";
			}
			return s_fingerprint ?? "?";
		}

		/// <summary>Lesbare Kurzform für Hinweise: Mod, Version, Szenen, Prüfsumme.</summary>
		public static string Summary(string fingerprint) =>
			$"{Main.Mod?.Info?.Id ?? "TrackPlacer"} {fingerprint} ({MpCompat.SceneSummary})";

		/// <summary>Host: Stellung aller eigenen Weichen (für Spieler, die später dazukommen).</summary>
		public static List<KeyValuePair<string, int>> AllSwitchStates()
		{
			var list = new List<KeyValuePair<string, int>>();
			foreach (var kv in JunctionBuilder.Built)
			{
				var j = kv.Value?.junction;
				if (j != null) list.Add(new KeyValuePair<string, int>(kv.Key, (int)j.selectedBranch));
			}
			return list;
		}

		/// <summary>Stellung vom Host/Mitspieler übernehmen. Nicht gebaute Weichen merken sich die Stellung für den Bau.</summary>
		public static void OnRemoteSwitch(string switchId, int branch)
		{
			if (string.IsNullOrEmpty(switchId) || branch < 0 || branch > 1) return;
			try
			{
				if (JunctionBuilder.Built.TryGetValue(switchId, out var bs) && bs?.junction != null)
				{
					if ((int)bs.junction.selectedBranch != branch)
						MpCompat.ApplyRemote(() => bs.junction.Switch(Junction.SwitchMode.REGULAR, (byte)branch));
				}
				else LayoutStore.SetSwitchState(switchId, branch);
			}
			catch (Exception e) { Main.Log($"MP: Weiche {switchId} nicht gestellt: {e.Message}"); }
		}

		/// <summary>Client: Kennung des Hosts prüfen. false = abweichend (Hinweis wird angezeigt).</summary>
		public static bool CheckHost(string hostFingerprint, string hostSummary)
		{
			string mine = Fingerprint();
			if (string.Equals(mine, hostFingerprint, StringComparison.Ordinal))
			{
				Main.Log("MP: Gleisplan stimmt mit dem Host überein (" + mine + ")");
				return true;
			}
			string text = MpCompat.Text("mp.mismatch", hostSummary, Summary(mine));
			Main.Log(text.Replace('\n', ' '));
			MpNotice.Show(text);
			return false;
		}

		/// <summary>Host: ein Spieler hat einen anderen Gleisplan.</summary>
		public static void OnClientMismatch(string player, string summary)
		{
			string text = MpCompat.Text("mp.mismatch.host", string.IsNullOrEmpty(player) ? "?" : player, summary);
			Main.Log(text);
			MpNotice.Show(text);
		}
	}
}
