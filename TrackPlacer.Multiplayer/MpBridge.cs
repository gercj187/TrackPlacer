using MPAPI;
using MPAPI.Interfaces;
using MPAPI.Types;

namespace TrackPlacer.Multiplayer
{
	/// <summary>
	/// Multiplayer-Anbindung (eigene DLL, nur geladen wenn dv-multiplayer aktiv ist – siehe MpCompat).
	/// Host ist autoritativ: er verteilt Weichenstellungen und gibt beim Beitreten seine Gleisplan-Kennung vor.
	/// </summary>
	public class MpBridge : IMpBridge
	{
		private bool _hooked;

		public void Init(string modId, bool registerCompatibility)
		{
			if (_hooked || !MultiplayerAPI.IsMultiplayerLoaded) return;
			_hooked = true;

			// Play: muss bei Host und allen Clients installiert sein (Gleise müssen überall gleich sein)
			if (registerCompatibility)
				MultiplayerAPI.Instance.SetModCompatibility(modId, MultiplayerCompatibility.All);

			MultiplayerAPI.ServerStarted += OnServerStarted;
			MultiplayerAPI.ClientStarted += OnClientStarted;
			if (MultiplayerAPI.Server != null) OnServerStarted(MultiplayerAPI.Server);
			if (MultiplayerAPI.Client != null) OnClientStarted(MultiplayerAPI.Client);
		}

		public bool IsClientOnly() =>
			MultiplayerAPI.IsMultiplayerLoaded && MultiplayerAPI.Instance.IsConnected && !MultiplayerAPI.Instance.IsHost;

		private static bool IsHostWithServer() =>
			MultiplayerAPI.IsMultiplayerLoaded && MultiplayerAPI.Instance.IsHost && MultiplayerAPI.Server != null;

		public void SendSwitch(string switchId, int branch)
		{
			if (!MultiplayerAPI.IsMultiplayerLoaded || !MultiplayerAPI.Instance.IsConnected) return;
			var p = new TrackPlacerSwitchPacket { SwitchId = switchId ?? "", Branch = branch };
			if (IsHostWithServer()) MultiplayerAPI.Server.SendPacketToAll(p, true, true);
			else if (MultiplayerAPI.Client != null) MultiplayerAPI.Client.SendPacketToServer(p);
		}

		// ------------------------------------------------------------------ Host

		private static void OnServerStarted(IServer server)
		{
			// Client stellt eine Weiche → beim Host stellen und an alle verteilen
			server.RegisterPacket<TrackPlacerSwitchPacket>((p, player) =>
			{
				MpHooks.OnRemoteSwitch(p.SwitchId, p.Branch);
				server.SendPacketToAll(p, true, true);
			});
			server.RegisterPacket<TrackPlacerMismatchPacket>((p, player) => MpHooks.OnClientMismatch(player?.Username ?? "", p.Summary));

			// Beitretende Spieler: Gleisplan-Kennung prüfen lassen und alle Weichenstellungen schicken
			server.OnPlayerReady += player =>
			{
				string fp = MpHooks.Fingerprint();
				server.SendPacketToPlayer(new TrackPlacerHelloPacket { Fingerprint = fp, Summary = MpHooks.Summary(fp) }, player);
				foreach (var kv in MpHooks.AllSwitchStates())
					server.SendPacketToPlayer(new TrackPlacerSwitchPacket { SwitchId = kv.Key, Branch = kv.Value }, player);
			};
		}

		// ------------------------------------------------------------------ Client

		private static void OnClientStarted(IClient client)
		{
			client.RegisterPacket<TrackPlacerHelloPacket>(p =>
			{
				if (MultiplayerAPI.Instance.IsHost) return;
				if (!MpHooks.CheckHost(p.Fingerprint, p.Summary))
					client.SendPacketToServer(new TrackPlacerMismatchPacket { Summary = MpHooks.Summary(MpHooks.Fingerprint()) });
			});
			client.RegisterPacket<TrackPlacerSwitchPacket>(p =>
			{
				if (MultiplayerAPI.Instance.IsHost) return;
				MpHooks.OnRemoteSwitch(p.SwitchId, p.Branch);
			});
		}
	}
}
