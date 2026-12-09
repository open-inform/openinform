namespace OpenInform.Server.Security;

/// <summary>Protects short-lived and persisted controller credentials with an installation key.</summary>
public interface ISecretProtector
{
    string Protect(string plaintext);

    string Unprotect(string protectedText);
}
