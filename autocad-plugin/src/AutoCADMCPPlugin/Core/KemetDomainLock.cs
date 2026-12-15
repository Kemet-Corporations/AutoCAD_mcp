// Kemet Domain Lock: who may use a Kemet package on this PC.
//
// MASTER COPY: Kemet-KeyMaker\shared\KemetDomainLock.cs. Copy this file
// UNCHANGED into every Kemet package (Kemet Addons, Kemet Addons Legacy,
// Kemet-ToolBox, Kemet Navis Addons, Kemet AutoCAD Addons). To change a value,
// change it here and copy the file again.
//
// No Revit, Navisworks or AutoCAD API: plain C# 7.3, builds on .NET Framework
// 4.8 and .NET 8. Offline: no network call.
//
// Rules (spec "Kemet Domain Lock Spec" in the Kemet Revit Tools project):
//   1. Windows account on the Kemet domain (matched by the domain SID) -> on.
//   2. Otherwise a valid unlock key in %AppData%\Kemet\unlock.key   -> on.
//   3. Otherwise locked (only when Enforce is true; watch mode locks nobody).
//   4. If the check itself fails -> on (a bug must never lock the office).
//
// How a package uses it, once at startup:
//   AccessDecision d = KemetDomainLock.Check("Kemet Addons");
//   if (KemetDomainLock.ToolsEnabled) { ...make the buttons... }
//   if (KemetDomainLock.TakeReminder()) { ...show KemetDomainLock.ReminderText... }
//   About window: KemetDomainLock.AboutLine

// .NET 8 projects with nullable checks on: this file is written without
// annotations (C# 7.3 for .NET Framework 4.8), so switch the checks off here.
#if NETCOREAPP3_0_OR_GREATER
#nullable disable
#endif

using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Kemet.DomainLock
{
    internal static class KemetDomainLock
    {
        /// <summary>
        /// False = watch mode: decide and log, lock nobody. Set to true only after
        /// the About window on an office PC says "Kemet domain account".
        /// </summary>
        public static readonly bool Enforce = false;

        /// <summary>
        /// Kemet's domain SID: "whoami /user" on an office PC minus the last
        /// "-number". Not a secret.
        /// </summary>
        public const string KemetDomainSid = "S-1-5-21-3027076946-1844336832-1425193647";

        /// <summary>
        /// Public half of the signing key (Key Maker shows it with a Copy button).
        /// It can only check keys, not make them, so it is not a secret.
        /// Empty = unlock keys are not accepted yet.
        /// </summary>
        public const string PublicKey = "HtRJVISOEfblUbRdjFauM2ikbIWZoo3UaiKNLso6unnh/1ZBMI9uqlSLLkrK0f5/xFdclwtm4YtlnGkLHQ9IAg==";

        /// <summary>The reminder shows in the last this-many days of a key.</summary>
        public const int ReminderDays = 5;

        /// <summary>Who makes keys; shown in messages.</summary>
        public const string KeyIssuer = "Ali Ezzat";

        public const string LockedText =
            "Kemet tools run on Kemet PCs only.\n\n" +
            "Working from home or another PC? Ask " + KeyIssuer + " for an unlock key, " +
            "put it in %AppData%\\Kemet\\ and restart the program.";

        public static string KemetFolder
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kemet");
            }
        }

        public static string KeyPath { get { return Path.Combine(KemetFolder, "unlock.key"); } }

        public static string LogPath { get { return Path.Combine(KemetFolder, "DomainLock.log"); } }

        private static AccessDecision _current;

        /// <summary>The decision of this session; made on first use.</summary>
        public static AccessDecision Current
        {
            get
            {
                if (_current == null) Check(null);
                return _current;
            }
        }

        /// <summary>Whether the package turns its tools on this session.</summary>
        public static bool ToolsEnabled { get { return !Enforce || Current.Allowed; } }

        /// <summary>True in the last <see cref="ReminderDays"/> days of an unlock key.</summary>
        public static bool ShowReminder
        {
            get
            {
                AccessDecision d = Current;
                return d.Reason == AccessReason.UnlockKey && d.Key != null && d.Key.DaysLeft <= ReminderDays;
            }
        }

        public static string ReminderText
        {
            get
            {
                AccessDecision d = Current;
                if (d.Key == null || d.Key.Info == null) return "";
                int left = d.Key.DaysLeft;
                string when = left <= 0 ? "today" : left == 1 ? "tomorrow" : "in " + left + " days";
                return "Your Kemet unlock key ends " + when + " (" + UnlockKey.FormatDate(d.Key.Info.Expires) +
                       "). Ask " + KeyIssuer + " for a new one.";
            }
        }

        /// <summary>
        /// True at most once a day per Windows user, across all Kemet packages: show the
        /// reminder now. Remembers the day in %AppData%\Kemet\reminder-shown.txt.
        /// </summary>
        public static bool TakeReminder()
        {
            if (!ShowReminder) return false;
            try
            {
                string path = Path.Combine(KemetFolder, "reminder-shown.txt");
                string today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (File.Exists(path) && File.ReadAllText(path).Trim() == today) return false;
                Directory.CreateDirectory(KemetFolder);
                File.WriteAllText(path, today);
            }
            catch
            {
                // Could not remember the day: show the reminder anyway.
            }
            return true;
        }

        /// <summary>One line for the About window.</summary>
        public static string AboutLine
        {
            get { return "Access: " + Current.Summary + (Enforce ? "" : " [watch mode, nobody is locked]"); }
        }

        /// <summary>
        /// Decides once per session, remembers and logs. Never throws: if the
        /// check fails, the tools stay on.
        /// </summary>
        public static AccessDecision Check(string packageName)
        {
            if (_current != null) return _current;

            AccessDecision d;
            try
            {
                d = Decide(AccountDomainSid(), Environment.UserDomainName + "\\" + Environment.UserName,
                           ReadKey(), DateTime.Today, KemetDomainSid, PublicKey);
            }
            catch (Exception ex)
            {
                d = new AccessDecision(true, AccessReason.CheckFailed,
                    "check failed (" + ex.Message + "), tools left on", null);
            }

            _current = d;
            Log(packageName, d);
            return d;
        }

        /// <summary>The whole rule with nothing read from the PC, so it can be tested.</summary>
        internal static AccessDecision Decide(string accountDomainSid, string account, string keyText,
                                              DateTime today, string kemetSid, string publicKey)
        {
            if (!string.IsNullOrEmpty(kemetSid) &&
                string.Equals(accountDomainSid, kemetSid, StringComparison.OrdinalIgnoreCase))
                return new AccessDecision(true, AccessReason.DomainAccount,
                    "Kemet domain account (" + account + ")", null);

            KeyCheck key = UnlockKey.Check(keyText, publicKey, today);
            if (key.IsValid)
                return new AccessDecision(true, AccessReason.UnlockKey, key.Message, key);

            return new AccessDecision(false, AccessReason.Locked,
                "not a Kemet PC (" + account + ", domain SID " + (accountDomainSid ?? "none") + "). " +
                key.Message, key);
        }

        private static string ReadKey()
        {
            string path = KeyPath;
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }

        /// <summary>
        /// The domain part of the logged-on account's SID, known from the logon
        /// itself (cached domain logons included). A local account gives the
        /// PC's own SID, which never equals Kemet's.
        /// </summary>
        private static string AccountDomainSid()
        {
            using (WindowsIdentity me = WindowsIdentity.GetCurrent())
            {
                SecurityIdentifier user = me.User;
                return user == null || user.AccountDomainSid == null ? null : user.AccountDomainSid.Value;
            }
        }

        private static void Log(string packageName, AccessDecision d)
        {
            try
            {
                Directory.CreateDirectory(KemetFolder);
                string path = LogPath;
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 200 * 1024)
                {
                    string[] lines = File.ReadAllLines(path);
                    int keep = lines.Length / 2;
                    var rest = new string[keep];
                    Array.Copy(lines, lines.Length - keep, rest, 0, keep);
                    File.WriteAllLines(path, rest);
                }

                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) +
                              "  " + (packageName ?? "?") + "  " + (d.Allowed ? "ALLOWED" : "LOCKED") +
                              "  " + d.Summary + (Enforce ? "" : "  [watch mode]") + Environment.NewLine;
                File.AppendAllText(path, line);
            }
            catch
            {
                // Logging must never stop a package from loading.
            }
        }
    }

    internal enum AccessReason { DomainAccount, UnlockKey, Locked, CheckFailed }

    internal sealed class AccessDecision
    {
        public AccessDecision(bool allowed, AccessReason reason, string summary, KeyCheck key)
        {
            Allowed = allowed;
            Reason = reason;
            Summary = summary;
            Key = key;
        }

        public bool Allowed { get; private set; }
        public AccessReason Reason { get; private set; }
        public string Summary { get; private set; }

        /// <summary>The unlock key check, when a key was looked at.</summary>
        public KeyCheck Key { get; private set; }
    }

    /// <summary>
    /// The unlock key file, one line:  KEMETKEY1.&lt;payload&gt;.&lt;signature&gt;
    ///   payload   = base64url of UTF-8 lines: "1", id, name, issued, expires (yyyy-MM-dd)
    ///   signature = base64url, ECDSA P-256 over SHA-256 (IEEE P1363, 64 bytes)
    /// Public key = base64 of X (32 bytes) followed by Y (32 bytes).
    /// </summary>
    internal static class UnlockKey
    {
        public const string Prefix = "KEMETKEY1.";
        public const string DateFormat = "yyyy-MM-dd";
        public const int MaxNameLength = 80;

        /// <summary>The bytes that are signed. Key Maker signs exactly these.</summary>
        public static byte[] Payload(KeyInfo info)
        {
            string text = "1\n" + info.Id + "\n" + CleanName(info.Name) + "\n" +
                          FormatDate(info.Issued) + "\n" + FormatDate(info.Expires);
            return Encoding.UTF8.GetBytes(text);
        }

        /// <summary>Builds the key text from the payload and its signature.</summary>
        public static string Build(KeyInfo info, byte[] signature)
        {
            return Prefix + ToB64(Payload(info)) + "." + ToB64(signature);
        }

        /// <summary>Everything that decides whether a key opens the tools today. Never throws.</summary>
        public static KeyCheck Check(string text, string publicKey, DateTime today)
        {
            if (string.IsNullOrWhiteSpace(text))
                return new KeyCheck(KeyStatus.Missing, "No unlock key on this PC.", null, 0);

            text = text.Trim();
            if (!text.StartsWith(Prefix, StringComparison.Ordinal))
                return new KeyCheck(KeyStatus.Damaged, "The unlock key file is not a Kemet key.", null, 0);

            string[] parts = text.Substring(Prefix.Length).Split('.');
            if (parts.Length != 2)
                return new KeyCheck(KeyStatus.Damaged, "The unlock key file is damaged.", null, 0);

            byte[] body, sig;
            KeyInfo info;
            try
            {
                body = FromB64(parts[0]);
                sig = FromB64(parts[1]);
                info = ParsePayload(body);
            }
            catch (FormatException)
            {
                return new KeyCheck(KeyStatus.Damaged, "The unlock key file is damaged.", null, 0);
            }

            if (string.IsNullOrWhiteSpace(publicKey))
                return new KeyCheck(KeyStatus.NoPublicKey,
                    "This version does not accept unlock keys yet.", info, 0);

            if (!Verify(body, sig, publicKey))
                return new KeyCheck(KeyStatus.NotKemet,
                    "The unlock key was not made by Kemet, or it has been edited.", info, 0);

            if (today.Date < info.Issued.AddDays(-1))
                return new KeyCheck(KeyStatus.NotYetValid,
                    "The unlock key for " + info.Name + " starts on " + FormatDate(info.Issued) +
                    ". Check this PC's date.", info, 0);

            int daysLeft = (info.Expires.Date - today.Date).Days;
            if (daysLeft < 0)
                return new KeyCheck(KeyStatus.Expired,
                    "The unlock key for " + info.Name + " ended on " + FormatDate(info.Expires) + ".", info, daysLeft);

            return new KeyCheck(KeyStatus.Valid,
                "Unlock key: " + info.Name + ", until " + FormatDate(info.Expires) +
                " (" + daysLeft + (daysLeft == 1 ? " day" : " days") + " left)", info, daysLeft);
        }

        public static string CleanName(string name)
        {
            string n = (name ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return n.Length > MaxNameLength ? n.Substring(0, MaxNameLength) : n;
        }

        public static string FormatDate(DateTime d)
        {
            return d.ToString(DateFormat, CultureInfo.InvariantCulture);
        }

        private static KeyInfo ParsePayload(byte[] body)
        {
            string[] lines = Encoding.UTF8.GetString(body).Split('\n');
            if (lines.Length != 5 || lines[0] != "1")
                throw new FormatException("payload");
            return new KeyInfo
            {
                Id = lines[1],
                Name = lines[2],
                Issued = DateTime.ParseExact(lines[3], DateFormat, CultureInfo.InvariantCulture),
                Expires = DateTime.ParseExact(lines[4], DateFormat, CultureInfo.InvariantCulture),
            };
        }

        private static bool Verify(byte[] body, byte[] sig, string publicKey)
        {
            try
            {
                byte[] xy = Convert.FromBase64String(publicKey.Trim());
                if (xy.Length != 64) return false;
                var x = new byte[32];
                var y = new byte[32];
                Array.Copy(xy, 0, x, 0, 32);
                Array.Copy(xy, 32, y, 0, 32);

                var p = new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    Q = new ECPoint { X = x, Y = y },
                };
                using (ECDsa ec = ECDsa.Create(p))
                {
                    return ec.VerifyData(body, sig, HashAlgorithmName.SHA256);
                }
            }
            catch (CryptographicException)
            {
                return false;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        public static string ToB64(byte[] bytes)
        {
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        public static byte[] FromB64(string s)
        {
            s = s.Replace('-', '+').Replace('_', '/');
            switch (s.Length % 4)
            {
                case 2: s += "=="; break;
                case 3: s += "="; break;
                case 1: throw new FormatException("base64");
            }
            return Convert.FromBase64String(s);
        }
    }

    internal sealed class KeyInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public DateTime Issued { get; set; }
        public DateTime Expires { get; set; }
    }

    internal enum KeyStatus { Valid, Missing, Damaged, NoPublicKey, NotKemet, NotYetValid, Expired }

    internal sealed class KeyCheck
    {
        public KeyCheck(KeyStatus status, string message, KeyInfo info, int daysLeft)
        {
            Status = status;
            Message = message;
            Info = info;
            DaysLeft = daysLeft;
        }

        public KeyStatus Status { get; private set; }
        public string Message { get; private set; }

        /// <summary>What the key says; filled once the file could be read, even if invalid.</summary>
        public KeyInfo Info { get; private set; }

        public int DaysLeft { get; private set; }
        public bool IsValid { get { return Status == KeyStatus.Valid; } }
    }
}
