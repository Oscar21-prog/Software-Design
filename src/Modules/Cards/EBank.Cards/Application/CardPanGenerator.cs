using EBank.BuildingBlocks.Errors;
using System.Security.Cryptography;
using System.Text;

namespace EBank.Cards.Application;

public sealed class CardPanGenerator
{
    private readonly Lazy<byte[]> _encryptionKey;
    private readonly Lazy<byte[]> _hashKey;

    public CardPanGenerator(string? base64Key)
    {
        _encryptionKey = new Lazy<byte[]>(() => DecodeEncryptionKey(base64Key));
        _hashKey = new Lazy<byte[]>(() => HMACSHA256.HashData(
            _encryptionKey.Value, Encoding.UTF8.GetBytes("EBank:Cards:panHash")));
    }

    public GeneratedCardPan Generate()
    {
        var key = _encryptionKey.Value;
        var prefixAndRandom = $"400000{RandomNumberGenerator.GetInt32(1_000_000_000):D9}";
        var pan = prefixAndRandom + CalculateCheckDigit(prefixAndRandom);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipherText = new byte[16];
        var tag = new byte[16];

        using (var aes = new AesGcm(key, tag.Length))
            aes.Encrypt(nonce, Encoding.ASCII.GetBytes(pan), cipherText, tag);

        var encrypted = new byte[nonce.Length + tag.Length + cipherText.Length];
        Buffer.BlockCopy(nonce, 0, encrypted, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, encrypted, nonce.Length, tag.Length);
        Buffer.BlockCopy(cipherText, 0, encrypted, nonce.Length + tag.Length, cipherText.Length);

        return new GeneratedCardPan(
            Convert.ToBase64String(encrypted),
            Convert.ToHexString(HMACSHA256.HashData(_hashKey.Value, Encoding.ASCII.GetBytes(pan))),
            pan[^4..]);
    }

    public string HashPan(string pan) =>
        Convert.ToHexString(HMACSHA256.HashData(_hashKey.Value, Encoding.ASCII.GetBytes(pan)));

    private static byte[] DecodeEncryptionKey(string? base64Key)
    {
        if (string.IsNullOrWhiteSpace(base64Key))
            throw new EBankException("INTERNAL_ERROR", "Card number encryption is not configured.", 500);

        byte[] key;
        try
        {
            key = Convert.FromBase64String(base64Key);
        }
        catch (FormatException)
        {
            throw new EBankException("INTERNAL_ERROR", "Card number encryption is not configured.", 500);
        }

        if (key.Length != 32)
            throw new EBankException("INTERNAL_ERROR", "Card number encryption is not configured.", 500);
        return key;
    }

    private static int CalculateCheckDigit(string prefix)
    {
        var sum = 0;
        var doubleDigit = true;
        for (var index = prefix.Length - 1; index >= 0; index--)
        {
            var digit = prefix[index] - '0';
            if (doubleDigit)
            {
                digit *= 2;
                if (digit > 9) digit -= 9;
            }
            sum += digit;
            doubleDigit = !doubleDigit;
        }

        return (10 - sum % 10) % 10;
    }
}

public sealed record GeneratedCardPan(string EncryptedPan, string PanHash, string Last4);
