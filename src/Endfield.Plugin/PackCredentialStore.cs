using Arietta.Core;
using Arietta.Helpers;
using Arietta.Features.GamePacks;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Endfield.Plugin;

public static class PackCredentialStore
{
    public static string DataDir(GamePack pack) =>
        Path.Combine(AppConfig.LocalFolder, "gamepacks", Sanitize(pack.Id));

    internal sealed class CredentialFile
    {
        [JsonPropertyName("credential")]
        public string Credential { get; set; } = "";

        [JsonPropertyName("accounts")]
        public List<Arietta.Features.GamePacks.PackAccountEntry> Accounts { get; set; } = [];
    }

    private static CredentialFile ReadCredentialFile(GamePack pack)
    {
        var file = new CredentialFile();
        try
        {

            file.Credential = PackDataStore.GetText(pack.Id, PackDataStore.CommunityCredentialName) ?? "";
            foreach (string name in PackDataStore.List(pack.Id, PackDataStore.CommunityAccountPrefix))
            {
                if (PackDataStore.GetText(pack.Id, name) is not { Length: > 0 } text)
                {
                    continue;
                }
                if (JsonSerializer.Deserialize<PackAccountEntry>(text) is { } entry
                    && !string.IsNullOrEmpty(entry.Credential))
                {
                    file.Accounts.Add(entry);
                }
            }
            DedupeAccounts(file);
            return file;
        }
        catch { }
        return file;
    }

    private static void WriteCredentialFile(GamePack pack, CredentialFile file)
    {
        try
        {
            file.Accounts.RemoveAll(a => string.IsNullOrEmpty(a.Credential));
            PackDataStore.SetText(pack.Id, PackDataStore.CommunityCredentialName, file.Credential);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var account in file.Accounts)
            {
                string key = PackDataStore.AccountKey(account);
                keys.Add(key);
                PackDataStore.SetText(pack.Id, PackDataStore.CommunityAccountPrefix + key,
                    JsonSerializer.Serialize(account));
            }

            foreach (string name in PackDataStore.List(pack.Id, PackDataStore.CommunityAccountPrefix))
            {
                if (!keys.Contains(name[PackDataStore.CommunityAccountPrefix.Length..]))
                {
                    PackDataStore.Delete(pack.Id, name);
                }
            }
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogWarning(ex, "Pack community credential write failed");
        }
    }

    public static string ReadCredential(GamePack pack) => ReadCredentialFile(pack).Credential;

    public static List<Arietta.Features.GamePacks.PackAccountEntry> ReadAccounts(GamePack pack)
    {
        CredentialFile file = ReadCredentialFile(pack);
        string current = file.Credential;
        foreach (var entry in file.Accounts)
        {
            if (entry.Credential == current)
            {
                entry.IsCurrent = true;
            }
        }
        return file.Accounts;
    }

    public static void SetCredential(GamePack pack, string credential)
    {
        if (string.IsNullOrEmpty(credential))
        {
            return;
        }
        CredentialFile file = ReadCredentialFile(pack);
        file.Credential = credential;
        MergeAccount(file.Accounts, credential, "", "", 0);
        WriteCredentialFile(pack, file);
    }

    public static void UpdateAccountInfo(GamePack pack, string credential, string name,
        string avatar, int level, string uid)
    {
        if (string.IsNullOrEmpty(credential))
        {
            return;
        }
        CredentialFile file = ReadCredentialFile(pack);
        MergeAccount(file.Accounts, credential, name, avatar, level, uid);
        WriteCredentialFile(pack, file);
    }

    private static void DedupeAccounts(CredentialFile file)
    {
        var kept = new List<Arietta.Features.GamePacks.PackAccountEntry>();
        var indexByUid = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in file.Accounts)
        {
            if (string.IsNullOrEmpty(entry.Credential))
            {
                continue;
            }
            if (!string.IsNullOrEmpty(entry.Uid)
                && indexByUid.TryGetValue(entry.Uid, out int index))
            {
                if (entry.Credential == file.Credential)
                {
                    kept[index] = entry;
                }
                continue;
            }
            if (!string.IsNullOrEmpty(entry.Uid))
            {
                indexByUid[entry.Uid] = kept.Count;
            }
            kept.Add(entry);
        }
        file.Accounts = kept;
    }

    public static string AccountId(Arietta.Features.GamePacks.PackAccountEntry account)
        => PackDataStore.AccountKey(account);

    public static Arietta.Features.GamePacks.PackAccountEntry? FindByAccountId(GamePack pack, string id)
        => ReadAccounts(pack).FirstOrDefault(a => AccountId(a) == id);

    private static void MergeAccount(List<Arietta.Features.GamePacks.PackAccountEntry> accounts,
        string credential, string name, string avatar, int level, string uid = "")
    {
        if (string.IsNullOrEmpty(credential))
        {
            return;
        }
        var found = accounts.FirstOrDefault(a => a.Credential == credential);
        bool added = found is null;
        found ??= new Arietta.Features.GamePacks.PackAccountEntry { Credential = credential };
        if (name.Length > 0) found.Name = name;
        if (avatar.Length > 0) found.Avatar = avatar;
        if (level > 0) found.Level = level;
        if (uid.Length > 0) found.Uid = uid;
        if (added) accounts.Add(found);
    }

    public static string Sanitize(string value)
    {
        string s = Regex.Replace((value ?? "").ToLowerInvariant(), "[^a-z0-9-]", "-");
        return s.Trim('-') is { Length: > 0 } t ? t : "default";
    }
}
