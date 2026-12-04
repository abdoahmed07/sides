namespace JobSearch.Core.Fetching;

/// <summary>The ads couldn't be fetched. The message says why, in plain words.</summary>
public sealed class AdSourceException(string message, Exception? inner = null) : Exception(message, inner);
