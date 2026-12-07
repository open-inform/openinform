namespace OpenInform.Core.Inform;

/// <summary>
/// Envelope or payload validation failure. Carries the HTTP status the
/// controller should answer with, per the status table in
/// docs/protocol/03-inform-envelope.md.
/// </summary>
public sealed class InformProtocolException : Exception
{
    public InformProtocolException(string message, int httpStatus = 400)
        : base(message)
    {
        HttpStatus = httpStatus;
    }

    /// <summary>HTTP status mapped from the failure (400/404/408/503).</summary>
    public int HttpStatus { get; }
}
