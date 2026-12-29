using System.Security.Cryptography;
using System.Text;
using MongoDB.Bson;
using MongoDB.Driver;

namespace SilverPalace.Database;

public sealed class MongoAccountStore : IAccountStore
{
    private const string SdkUidAlphabet = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string TokenAlphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    private const long DefaultTokenLifetimeMs = 30L * 24 * 60 * 60 * 1000;
    private const int Pbkdf2Iterations = 100_000;

    private readonly IMongoCollection<BsonDocument> _accounts;
    private readonly TimeProvider _clock;

    public MongoAccountStore(IMongoDatabase database, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _accounts = EnsureCollection(database, "accounts");
        EnsureIndexes();
    }

    private static IMongoCollection<BsonDocument> EnsureCollection(IMongoDatabase database, string name)
    {
        try
        {
            database.CreateCollection(name);
        }
        catch (MongoCommandException ex) when (ex.Code == 48)
        {
        }
        return database.GetCollection<BsonDocument>(name);
    }

    private void EnsureIndexes()
    {
        var keys = Builders<BsonDocument>.IndexKeys;
        _accounts.Indexes.CreateMany(
        [
            new CreateIndexModel<BsonDocument>(keys.Ascending("channelUid"),
                new CreateIndexOptions { Name = "accounts_channel_uid_unique", Unique = true }),
            new CreateIndexModel<BsonDocument>(keys.Ascending("passportId"),
                new CreateIndexOptions { Name = "accounts_passport_id_unique", Unique = true }),
            new CreateIndexModel<BsonDocument>(keys.Ascending("phone"),
                new CreateIndexOptions<BsonDocument>
                {
                    Name = "accounts_phone_unique",
                    Unique = true,
                    PartialFilterExpression = new BsonDocument("phone", new BsonDocument("$type", "string"))
                }),
            new CreateIndexModel<BsonDocument>(keys.Ascending("email"),
                new CreateIndexOptions<BsonDocument>
                {
                    Name = "accounts_email_unique",
                    Unique = true,
                    PartialFilterExpression = new BsonDocument("email", new BsonDocument("$type", "string"))
                }),
            new CreateIndexModel<BsonDocument>(keys.Ascending("udid"),
                new CreateIndexOptions { Name = "accounts_udid_idx", Sparse = true }),
            new CreateIndexModel<BsonDocument>(keys.Ascending("heiToken"),
                new CreateIndexOptions { Name = "accounts_heitoken_idx" }),
            new CreateIndexModel<BsonDocument>(keys.Ascending("channelToken"),
                new CreateIndexOptions { Name = "accounts_channeltoken_idx" })
        ]);
    }

    public async Task<AccountRecord?> FindByTokenAsync(string? heiToken, string? channelToken)
    {
        if (!string.IsNullOrWhiteSpace(heiToken))
        {
            var doc = await _accounts.Find(Builders<BsonDocument>.Filter.Eq("heiToken", heiToken.Trim()))
                .FirstOrDefaultAsync();
            if (doc != null) return FromDocument(doc);
        }
        if (!string.IsNullOrWhiteSpace(channelToken))
        {
            var doc = await _accounts.Find(Builders<BsonDocument>.Filter.Eq("channelToken", channelToken.Trim()))
                .FirstOrDefaultAsync();
            if (doc != null) return FromDocument(doc);
        }
        return null;
    }

    public async Task<AccountRecord?> FindByIdentifierAsync(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier)) return null;
        var trimmed = identifier.Trim();
        var normalizedPhone = NormalizePhone(trimmed);
        var filters = new List<FilterDefinition<BsonDocument>>
        {
            Builders<BsonDocument>.Filter.Eq("_id", trimmed),
            Builders<BsonDocument>.Filter.Eq("channelUid", trimmed),
            Builders<BsonDocument>.Filter.Eq("udid", trimmed),
            Builders<BsonDocument>.Filter.Eq("email", trimmed.ToLowerInvariant())
        };
        if (normalizedPhone != null)
            filters.Add(Builders<BsonDocument>.Filter.Eq("phone", normalizedPhone));
        var doc = await _accounts.Find(Builders<BsonDocument>.Filter.Or(filters)).FirstOrDefaultAsync();
        return doc != null ? FromDocument(doc) : null;
    }

    public async Task<AccountRecord?> FetchOrCreateTokenSessionAsync(TokenSessionRequest request, bool autoCreate)
    {
        var nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        var heiToken = Clean(request.HeiToken);
        var channelToken = Clean(request.ChannelToken);
        var udid = Clean(request.Udid);
        var channelName = Clean(request.ChannelName) ?? "mobile";
        var subChannelName = Clean(request.SubChannelName);
        var platform = Clean(request.Platform) ?? "windows_release";

        var existing = await FindByTokenAsync(heiToken, channelToken);
        if (existing is null && udid is not null)
        {
            var byUdid = await _accounts.Find(Builders<BsonDocument>.Filter.Eq("udid", udid))
                .Sort(Builders<BsonDocument>.Sort.Descending("updatedAtMs"))
                .FirstOrDefaultAsync();
            if (byUdid != null) existing = FromDocument(byUdid);
        }

        if (existing is not null)
        {
            var updates = new List<UpdateDefinition<BsonDocument>>();
            var newHei = existing.HeiToken;
            var newChannel = existing.ChannelToken;
            var newExpire = existing.TokenExpireAtMs;
            if (existing.TokenExpireAtMs <= nowMs)
            {
                newHei = GenerateHeiToken();
                newChannel = GenerateChannelToken();
                newExpire = nowMs + DefaultTokenLifetimeMs;
                updates.Add(Builders<BsonDocument>.Update.Set("heiToken", newHei));
                updates.Add(Builders<BsonDocument>.Update.Set("channelToken", newChannel));
                updates.Add(Builders<BsonDocument>.Update.Set("tokenExpireAtMs", newExpire));
            }
            else if (heiToken is not null && string.IsNullOrWhiteSpace(existing.HeiToken))
            {
                newHei = heiToken;
                updates.Add(Builders<BsonDocument>.Update.Set("heiToken", newHei));
            }

            if (udid is not null && string.IsNullOrWhiteSpace(existing.Udid))
                updates.Add(Builders<BsonDocument>.Update.Set("udid", udid));
            if (platform != existing.Platform)
                updates.Add(Builders<BsonDocument>.Update.Set("platform", platform));
            updates.Add(Builders<BsonDocument>.Update.Set("updatedAtMs", nowMs));

            await _accounts.UpdateOneAsync(Builders<BsonDocument>.Filter.Eq("_id", existing.SdkUid),
                Builders<BsonDocument>.Update.Combine(updates));

            return existing with
            {
                HeiToken = newHei,
                ChannelToken = newChannel,
                TokenExpireAtMs = newExpire,
                Udid = existing.Udid ?? udid,
                Platform = platform,
                UpdatedAtMs = nowMs
            };
        }

        if (!autoCreate) return null;

        return await InsertNewAccountAsync(
            phone: null,
            email: null,
            passwordHash: null,
            udid: udid,
            channelName: channelName,
            subChannelName: subChannelName,
            platform: platform,
            isGuest: true,
            preferredHeiToken: heiToken,
            preferredChannelToken: channelToken);
    }

    public async Task<(AccountRecord? Account, string? Error)> LoginOrRegisterAsync(
        PassportLoginRequest request, bool autoCreate)
    {
        var nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        var phone = NormalizePhone(request.Phone ?? (LooksLikePhone(request.Account) ? request.Account : null));
        var email = NormalizeEmail(request.Email ?? (LooksLikeEmail(request.Account) ? request.Account : null));
        var rawAccount = Clean(request.Account);
        var udid = Clean(request.Udid);
        var channelName = Clean(request.ChannelName) ?? "mobile";
        var subChannelName = Clean(request.SubChannelName);
        var platform = Clean(request.Platform) ?? "windows_release";
        var password = Clean(request.Password);
        var verifyCode = Clean(request.VerifyCode);

        AccountRecord? existing = null;
        if (phone is not null)
            existing = await FindByFieldAsync("phone", phone);
        if (existing is null && email is not null)
            existing = await FindByFieldAsync("email", email);
        if (existing is null && rawAccount is not null)
            existing = await FindByIdentifierAsync(rawAccount);
        if (existing is null && phone is null && email is null && rawAccount is null && udid is not null)
            existing = await FindByFieldAsync("udid", udid);

        if (existing is not null)
        {
            if (existing.IsBanned(nowMs / 1000))
                return (existing, "ACCOUNT_BANNED");

            if (password is not null && !string.IsNullOrEmpty(existing.PasswordHash) && verifyCode is null)
            {
                if (!VerifyPassword(password, existing.PasswordHash))
                    return (null, "INVALID_PASSWORD");
            }

            var newHei = GenerateHeiToken();
            var newChannel = GenerateChannelToken();
            var newExpire = nowMs + DefaultTokenLifetimeMs;
            var updates = new List<UpdateDefinition<BsonDocument>>
            {
                Builders<BsonDocument>.Update.Set("heiToken", newHei),
                Builders<BsonDocument>.Update.Set("channelToken", newChannel),
                Builders<BsonDocument>.Update.Set("tokenExpireAtMs", newExpire),
                Builders<BsonDocument>.Update.Set("platform", platform),
                Builders<BsonDocument>.Update.Set("updatedAtMs", nowMs)
            };
            if (udid is not null && string.IsNullOrWhiteSpace(existing.Udid))
                updates.Add(Builders<BsonDocument>.Update.Set("udid", udid));
            if (password is not null && string.IsNullOrEmpty(existing.PasswordHash))
                updates.Add(Builders<BsonDocument>.Update.Set("passwordHash", HashPassword(password)));

            await _accounts.UpdateOneAsync(Builders<BsonDocument>.Filter.Eq("_id", existing.SdkUid),
                Builders<BsonDocument>.Update.Combine(updates));

            return (existing with
            {
                HeiToken = newHei,
                ChannelToken = newChannel,
                TokenExpireAtMs = newExpire,
                Udid = existing.Udid ?? udid,
                Platform = platform,
                UpdatedAtMs = nowMs
            }, null);
        }

        if (!request.IsRegister && !autoCreate)
            return (null, "ACCOUNT_NOT_FOUND");

        var created = await InsertNewAccountAsync(
            phone: phone,
            email: email,
            passwordHash: password is not null ? HashPassword(password) : null,
            udid: udid,
            channelName: channelName,
            subChannelName: subChannelName,
            platform: platform,
            isGuest: phone is null && email is null && rawAccount is null,
            preferredHeiToken: null,
            preferredChannelToken: null);
        return (created, null);
    }

    public async Task<bool> ResetPasswordAsync(string accountOrPhoneOrEmail, string newPassword)
    {
        var existing = await FindByIdentifierAsync(accountOrPhoneOrEmail);
        if (existing is null) return false;
        var nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        await _accounts.UpdateOneAsync(
            Builders<BsonDocument>.Filter.Eq("_id", existing.SdkUid),
            Builders<BsonDocument>.Update
                .Set("passwordHash", HashPassword(newPassword))
                .Set("updatedAtMs", nowMs));
        return true;
    }

    public Task<AccountRecord> CreateAccountAsync(string? phone, string? email, string? password,
        string? udid = null, string channelName = "mobile") =>
        InsertNewAccountAsync(
            phone: NormalizePhone(phone),
            email: NormalizeEmail(email),
            passwordHash: string.IsNullOrWhiteSpace(password) ? null : HashPassword(password),
            udid: Clean(udid),
            channelName: Clean(channelName) ?? "mobile",
            subChannelName: null,
            platform: "windows_release",
            isGuest: string.IsNullOrWhiteSpace(phone) && string.IsNullOrWhiteSpace(email),
            preferredHeiToken: null,
            preferredChannelToken: null);

    public async Task UpdateRelationsAsync(string? sdkUid, string? heiToken, string? channelUid, string? udid,
        string? nickname, string? platform, string? channelName)
    {
        AccountRecord? account = null;
        if (!string.IsNullOrWhiteSpace(sdkUid))
            account = await FindByFieldAsync("_id", sdkUid.Trim());
        if (account is null)
            account = await FindByTokenAsync(heiToken, null);
        if (account is null && !string.IsNullOrWhiteSpace(channelUid))
            account = await FindByFieldAsync("channelUid", channelUid.Trim());
        if (account is null) return;

        var nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        var updates = new List<UpdateDefinition<BsonDocument>>
        {
            Builders<BsonDocument>.Update.Set("updatedAtMs", nowMs)
        };
        if (Clean(udid) is { } cleanUdid && cleanUdid != account.Udid)
            updates.Add(Builders<BsonDocument>.Update.Set("udid", cleanUdid));
        if (Clean(nickname) is { } cleanNick)
            updates.Add(Builders<BsonDocument>.Update.Set("nickname", cleanNick));
        if (Clean(platform) is { } cleanPlatform)
            updates.Add(Builders<BsonDocument>.Update.Set("platform", cleanPlatform));
        if (Clean(channelName) is { } cleanChannel)
            updates.Add(Builders<BsonDocument>.Update.Set("channelName", cleanChannel));

        await _accounts.UpdateOneAsync(
            Builders<BsonDocument>.Filter.Eq("_id", account.SdkUid),
            Builders<BsonDocument>.Update.Combine(updates));
    }

    public async Task<AccountRecord?> SetMarketingSubscriptionAsync(string? heiToken, string? channelToken, bool enabled)
    {
        var account = await FindByTokenAsync(heiToken, channelToken);
        if (account is null) return null;
        var nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        await _accounts.UpdateOneAsync(
            Builders<BsonDocument>.Filter.Eq("_id", account.SdkUid),
            Builders<BsonDocument>.Update
                .Set("marketingSubscribed", enabled)
                .Set("updatedAtMs", nowMs));
        return account with { MarketingSubscribed = enabled, UpdatedAtMs = nowMs };
    }

    public async Task<AccountRecord?> SetBanAsync(string identifier, long banEndTimeUnixSeconds, string? reason)
    {
        var account = await FindByIdentifierAsync(identifier);
        if (account is null) return null;
        var nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        var update = Builders<BsonDocument>.Update
            .Set("banEndTime", banEndTimeUnixSeconds)
            .Set("updatedAtMs", nowMs);
        update = string.IsNullOrWhiteSpace(reason)
            ? update.Unset("banReason")
            : update.Set("banReason", reason.Trim());
        await _accounts.UpdateOneAsync(Builders<BsonDocument>.Filter.Eq("_id", account.SdkUid), update);
        return account with
        {
            BanEndTime = banEndTimeUnixSeconds,
            BanReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            UpdatedAtMs = nowMs
        };
    }

    public async Task<IReadOnlyList<AccountRecord>> ListAsync(int limit = 100)
    {
        var clamped = Math.Clamp(limit, 1, 500);
        var docs = await _accounts.Find(FilterDefinition<BsonDocument>.Empty)
            .Sort(Builders<BsonDocument>.Sort.Descending("updatedAtMs"))
            .Limit(clamped)
            .ToListAsync();
        return docs.Select(FromDocument).ToArray();
    }

    private async Task<AccountRecord?> FindByFieldAsync(string field, string value)
    {
        var doc = await _accounts.Find(Builders<BsonDocument>.Filter.Eq(field, value)).FirstOrDefaultAsync();
        return doc != null ? FromDocument(doc) : null;
    }

    private async Task<AccountRecord> InsertNewAccountAsync(
        string? phone,
        string? email,
        string? passwordHash,
        string? udid,
        string channelName,
        string? subChannelName,
        string platform,
        bool isGuest,
        string? preferredHeiToken,
        string? preferredChannelToken)
    {
        var nowMs = _clock.GetUtcNow().ToUnixTimeMilliseconds();
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var record = new AccountRecord(
                SdkUid: GenerateSdkUid(),
                PassportId: GeneratePassportId(),
                ChannelUid: GenerateChannelUid(),
                HeiToken: preferredHeiToken ?? GenerateHeiToken(),
                ChannelToken: preferredChannelToken ?? GenerateChannelToken(),
                TokenExpireAtMs: nowMs + DefaultTokenLifetimeMs,
                Phone: phone,
                Email: email,
                PasswordHash: passwordHash,
                Udid: udid,
                ChannelName: channelName,
                SubChannelName: subChannelName,
                Platform: platform,
                Nickname: phone is not null ? MaskPhone(phone) : null,
                IsGuest: isGuest,
                MarketingSubscribed: false,
                BanEndTime: 0,
                BanReason: null,
                CreatedAtMs: nowMs,
                UpdatedAtMs: nowMs);

            var doc = ToDocument(record);
            try
            {
                await _accounts.InsertOneAsync(doc);
                return record;
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                if (phone is not null && await FindByFieldAsync("phone", phone) is { } byPhone) return byPhone;
                if (email is not null && await FindByFieldAsync("email", email) is { } byEmail) return byEmail;
                if (attempt >= 5) throw;
            }
        }
        throw new InvalidOperationException("Failed to allocate unique account identifiers.");
    }

    private static BsonDocument ToDocument(AccountRecord r)
    {
        var doc = new BsonDocument
        {
            { "_id", r.SdkUid },
            { "passportId", r.PassportId },
            { "channelUid", r.ChannelUid },
            { "heiToken", r.HeiToken },
            { "channelToken", r.ChannelToken },
            { "tokenExpireAtMs", r.TokenExpireAtMs },
            { "channelName", r.ChannelName },
            { "platform", r.Platform },
            { "isGuest", r.IsGuest },
            { "marketingSubscribed", r.MarketingSubscribed },
            { "banEndTime", r.BanEndTime },
            { "createdAtMs", r.CreatedAtMs },
            { "updatedAtMs", r.UpdatedAtMs }
        };
        if (r.Phone is not null) doc.Add("phone", r.Phone);
        if (r.Email is not null) doc.Add("email", r.Email);
        if (r.PasswordHash is not null) doc.Add("passwordHash", r.PasswordHash);
        if (r.Udid is not null) doc.Add("udid", r.Udid);
        if (r.SubChannelName is not null) doc.Add("subChannelName", r.SubChannelName);
        if (r.Nickname is not null) doc.Add("nickname", r.Nickname);
        if (r.BanReason is not null) doc.Add("banReason", r.BanReason);
        return doc;
    }

    private static AccountRecord FromDocument(BsonDocument d) => new(
        SdkUid: d["_id"].AsString,
        PassportId: d["passportId"].ToInt64(),
        ChannelUid: d["channelUid"].AsString,
        HeiToken: d.GetValue("heiToken", "").AsString,
        ChannelToken: d.GetValue("channelToken", "").AsString,
        TokenExpireAtMs: d.GetValue("tokenExpireAtMs", 0L).ToInt64(),
        Phone: OptionalString(d, "phone"),
        Email: OptionalString(d, "email"),
        PasswordHash: OptionalString(d, "passwordHash"),
        Udid: OptionalString(d, "udid"),
        ChannelName: d.GetValue("channelName", "mobile").AsString,
        SubChannelName: OptionalString(d, "subChannelName"),
        Platform: d.GetValue("platform", "windows_release").AsString,
        Nickname: OptionalString(d, "nickname"),
        IsGuest: d.GetValue("isGuest", true).ToBoolean(),
        MarketingSubscribed: d.GetValue("marketingSubscribed", false).ToBoolean(),
        BanEndTime: d.GetValue("banEndTime", 0L).ToInt64(),
        BanReason: OptionalString(d, "banReason"),
        CreatedAtMs: d.GetValue("createdAtMs", 0L).ToInt64(),
        UpdatedAtMs: d.GetValue("updatedAtMs", 0L).ToInt64());

    private static string? OptionalString(BsonDocument d, string name) =>
        d.TryGetValue(name, out var value) && value.IsString ? value.AsString : null;

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? NormalizePhone(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var digits = new string(raw.Where(char.IsAsciiDigit).ToArray());
        if (digits.StartsWith("86", StringComparison.Ordinal) && digits.Length == 13)
            digits = digits[2..];
        return digits.Length >= 7 ? digits : null;
    }

    private static string? NormalizeEmail(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim().ToLowerInvariant();
        return trimmed.Contains('@') ? trimmed : null;
    }

    private static bool LooksLikePhone(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) && !raw.Contains('@') && NormalizePhone(raw) is { Length: >= 7 } p &&
        raw.Trim().All(c => char.IsAsciiDigit(c) || c is '-' or '+' or ' ');

    private static bool LooksLikeEmail(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) && raw.Contains('@');

    private static string MaskPhone(string phone) =>
        phone.Length >= 7 ? $"{phone[..3]}****{phone[^4..]}" : phone;

    public static string GenerateSdkUid() => RandomString(SdkUidAlphabet, 26);

    public static string GenerateChannelUid() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public static string GenerateHeiToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(96))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string GenerateChannelToken() => RandomString(TokenAlphabet, 32);

    public static long GeneratePassportId() =>
        140_000_000L + RandomNumberGenerator.GetInt32(100_000, 59_999_999);

    private static string RandomString(string alphabet, int length)
    {
        var chars = new char[length];
        for (var i = 0; i < length; i++)
            chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        return new string(chars);
    }

    private static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password), salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
        return $"{Convert.ToHexString(salt).ToLowerInvariant()}:{Convert.ToHexString(hash).ToLowerInvariant()}";
    }

    private static bool VerifyPassword(string password, string storedHash)
    {
        var parts = storedHash.Split(':');
        if (parts.Length != 2) return false;
        byte[] salt, expected;
        try
        {
            salt = Convert.FromHexString(parts[0]);
            expected = Convert.FromHexString(parts[1]);
        }
        catch (FormatException)
        {
            return false;
        }
        var actual = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password), salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
