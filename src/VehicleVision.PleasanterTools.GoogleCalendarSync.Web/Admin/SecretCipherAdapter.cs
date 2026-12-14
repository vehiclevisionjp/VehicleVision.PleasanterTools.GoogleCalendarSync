using VehicleVision.PleasanterTools.Core.Data;
using VehicleVision.PleasanterTools.Core.Security;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Admin;

/// <summary>Core.Data の <see cref="ISecretCipher"/>（管理者の TOTP の秘密などを守る）を、既存の <see cref="SecretProtector"/> で実装する。</summary>
internal sealed class SecretCipherAdapter(SecretProtector protector) : ISecretCipher
{
    public string Protect(string plaintext, string context) => protector.Protect(plaintext, context);

    public string Unprotect(string protectedValue, string context) => protector.Unprotect(protectedValue, context) ?? throw new System.Security.Cryptography.CryptographicException("復号できません。");
}
