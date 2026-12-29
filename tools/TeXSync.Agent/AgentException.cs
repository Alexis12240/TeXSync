namespace TeXSync.Agent;

/// <summary>Algo que el agente pidió mal: el mensaje le dice cómo pedirlo bien.</summary>
public sealed class AgentException(string message) : Exception(message);
