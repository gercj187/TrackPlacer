using MPAPI.Interfaces.Packets;

namespace TrackPlacer.Multiplayer
{
	// Gemeinsam für TrackPlacer.Multiplayer.dll und TrackPlacerPlay.Multiplayer.dll (gleiche Paketnamen → Editor-Host
	// und Play-Clients verstehen sich). Öffentliche Properties, parameterloser Konstruktor, Strings nie null.

	/// <summary>Host → Client beim Beitreten: Kennung des Gleisplans.</summary>
	public class TrackPlacerHelloPacket : IPacket
	{
		public string Fingerprint { get; set; } = "";
		public string Summary { get; set; } = "";
	}

	/// <summary>Client → Host: mein Gleisplan weicht ab (nur zur Anzeige beim Host).</summary>
	public class TrackPlacerMismatchPacket : IPacket
	{
		public string Summary { get; set; } = "";
	}

	/// <summary>Stellung einer eigenen Weiche (Client → Host → alle).</summary>
	public class TrackPlacerSwitchPacket : IPacket
	{
		public string SwitchId { get; set; } = "";
		public int Branch { get; set; }
	}
}
