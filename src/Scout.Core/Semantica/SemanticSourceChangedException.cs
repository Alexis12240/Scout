namespace Scout.Core;

// A normal document edit is recoverable per document. Lease loss and invalid
// backend contracts remain distinct errors that the coordinator must observe.
public sealed class SemanticSourceChangedException(string message):InvalidOperationException(message);
