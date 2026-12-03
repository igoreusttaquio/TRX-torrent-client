namespace TRX.Core.Peers;

/// <summary>O peer violou o protocolo. A conexão com ele deve ser encerrada.</summary>
public sealed class PeerProtocolException(string message) : Exception(message);
