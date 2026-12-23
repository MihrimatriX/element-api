namespace Element.Science.Catalog;

/// <summary>
/// The caller asked for something the catalogue does not offer. The message is written for that caller and says what to use instead.
/// Any other exception is a fault of ours.
/// </summary>
public sealed class InvalidQueryException(string message) : Exception(message);
