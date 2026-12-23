namespace Element.Gateway.Callers;

/// <summary>Who a valid access token names: the account and the web session it was issued for.</summary>
public readonly record struct WebSessionIdentity(Guid UserId, Guid SessionId);
