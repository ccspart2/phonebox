using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using PhoneBox.Agent;
using Xunit;

public sealed class MailMonitorTests : IDisposable
{
    private const string User = "me@example.test";
    private const string Password = "app-password-s3cret";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pb-mail-" + Guid.NewGuid().ToString("N"));
    private readonly FakeImap _imap = new();
    private readonly ListLogger<MailMonitor> _log = new();

    public MailMonitorTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _imap.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }

    // ---------------------------------------------------------------- set-up

    private object Account(string name = "Work", string? password = Password, string? folders = null, bool startTls = false, int? port = null) =>
        new { name, host = "127.0.0.1", port = port ?? _imap.Port, startTls, username = User, password, folders };

    private static string Json(object[] accounts, bool enabled = true, bool widget = true, bool pageEnabled = true, string? widgetAccounts = null,
        bool rule = false, string? ruleMatch = null) =>
        JsonSerializer.Serialize(new
        {
            mail = new { enabled, everySec = 60, accounts },
            pages = new[]
            {
                new { id = "home", title = "Home", enabled = true, widgets = Array.Empty<object>() },
                new { id = "p", title = "P", enabled = pageEnabled, widgets = widget ? new object[] { new { id = "m", type = "mail", x = 0, y = 0, w = 4, h = 3, options = new { accounts = widgetAccounts } } } : [] },
            },
            rules = rule ? new object[] { new { id = "r", name = "Mail", enabled = true, when = "mail-unread", match = ruleMatch, then = "notify" } } : [],
        });

    private ConfigStore Store(string json)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);
        return new ConfigStore(path);
    }

    private static void Save(ConfigStore store, string json)
    {
        File.WriteAllText(store.Path, json);
        File.SetLastWriteTimeUtc(store.Path, DateTime.UtcNow.AddSeconds(5)); // a new stamp, so the store reads it again
    }

    private MailMonitor Monitor(ConfigStore store) => new(store, _log)
    {
        ConfigCheck = TimeSpan.FromMilliseconds(50),
        CheckEvery = TimeSpan.FromMilliseconds(200),
        CertificateCheck = _imap.TrustOnlyMe,
    };

    private static async Task<T> Until<T>(Func<T> read, Func<T, bool> done, int ms = 10_000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        for (; ; await Task.Delay(25))
        {
            var v = read();
            if (done(v) || DateTime.UtcNow > until) return v;
        }
    }

    // ---------------------------------------------------------------- when it asks

    [Theory]
    [InlineData(false, true, true)]  // Mail off
    [InlineData(true, false, true)]  // no widget and no rule
    [InlineData(true, true, false)]  // the widget's page is off
    public async Task NoConnectionWithoutMailOrAUse(bool enabled, bool widget, bool pageEnabled)
    {
        var store = Store(Json([Account()], enabled, widget, pageEnabled));
        var monitor = Monitor(store);
        await monitor.StartAsync(CancellationToken.None);
        await Task.Delay(500);
        await monitor.StopAsync(CancellationToken.None);
        Assert.Equal(0, _imap.Connections);
        Assert.All(monitor.Snapshot(), s => Assert.Equal("off", s.State));
    }

    [Fact]
    public async Task OnlyTheAccountsAWidgetOrARuleNamesAreCounted()
    {
        var store = Store(Json([Account("Work"), Account("Home")], widgetAccounts: "home"));
        var monitor = Monitor(store);
        await monitor.StartAsync(CancellationToken.None);
        var s = await Until(monitor.Snapshot, l => l.Single(a => a.Name == "Home").State == "ok");
        await monitor.StopAsync(CancellationToken.None);
        Assert.Equal("off", s.Single(a => a.Name == "Work").State);
        Assert.Equal("ok", s.Single(a => a.Name == "Home").State);
    }

    // ---------------------------------------------------------------- what it reads

    [Fact]
    public async Task CountsWithStatusAloneAndNeverOpensFetchesOrMarksAnything()
    {
        _imap.Unseen["INBOX"] = 3;
        _imap.Unseen["Archive"] = 2;
        var store = Store(Json([Account(folders: "INBOX, Archive")]));
        var monitor = Monitor(store);
        await monitor.StartAsync(CancellationToken.None);
        var s = (await Until(monitor.Snapshot, l => l[0].State == "ok"))[0];
        await monitor.StopAsync(CancellationToken.None);

        Assert.Equal(("Work", "ok", 5), (s.Name, s.State, s.Unread));
        Assert.Equal([new MailFolderCount("INBOX", 3), new MailFolderCount("Archive", 2)], s.Folders);
        var verbs = _imap.Commands.Select(c => c.Split(' ', 3)[1].ToUpperInvariant()).ToHashSet();
        Assert.Subset(new HashSet<string> { "CAPABILITY", "LOGIN", "LIST", "NAMESPACE", "STATUS", "LOGOUT", "NOOP", "ID" }, verbs);
        Assert.Contains("STATUS", verbs);
        Assert.Contains(_imap.Commands, c => Regex.IsMatch(c, @"STATUS ""?INBOX""? \(UNSEEN\)", RegexOptions.IgnoreCase));
    }

    [Fact]
    public async Task StartTlsMustSucceedNeverAPlainSignIn()
    {
        using var plain = new FakeImap(implicitTls: false, startTls: true);
        var ok = await MailMonitor.TestAsync(Normalized(Account(startTls: true, port: plain.Port)), CancellationToken.None, plain.TrustOnlyMe);
        Assert.True(ok.Ok);
        Assert.Contains("STARTTLS", plain.Commands.Select(c => c.Split(' ')[1].ToUpperInvariant()));

        using var noTls = new FakeImap(implicitTls: false, startTls: false);
        var refused = await MailMonitor.TestAsync(Normalized(Account(startTls: true, port: noTls.Port)), CancellationToken.None, noTls.TrustOnlyMe);
        Assert.False(refused.Ok);
        Assert.Equal("tls", refused.ErrorKind);
        Assert.DoesNotContain(noTls.Commands, c => c.Contains("LOGIN", StringComparison.OrdinalIgnoreCase)); // the password never went out
    }

    [Fact]
    public async Task ACertificateTheSystemDoesNotTrustIsRefused()
    {
        var r = await MailMonitor.TestAsync(Normalized(Account()), CancellationToken.None); // the system's own check
        Assert.False(r.Ok);
        Assert.Equal("tls", r.ErrorKind);
        Assert.DoesNotContain(_imap.Commands, c => c.Contains("LOGIN", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AFolderThatIsNotThereIsReportedAndTheOthersStillCount()
    {
        _imap.Unseen["INBOX"] = 4;
        var r = await MailMonitor.TestAsync(Normalized(Account(folders: "INBOX, Nope")), CancellationToken.None, _imap.TrustOnlyMe);
        Assert.False(r.Ok);
        Assert.Equal("folder", r.ErrorKind);
        Assert.Equal([new MailFolderCount("INBOX", 4)], r.Folders);
    }

    [Fact]
    public async Task ARefusedPasswordIsNotTriedAgainUntilTheSettingsChange()
    {
        _imap.Password = "another";
        var store = Store(Json([Account()]));
        var monitor = Monitor(store);
        await monitor.StartAsync(CancellationToken.None);
        var s = (await Until(monitor.Snapshot, l => l[0].State == "error"))[0];
        Assert.Equal("auth", s.ErrorKind);
        await Task.Delay(800); // four count intervals
        Assert.Equal(1, _imap.Logins);

        _imap.Password = Password + "2";
        Save(store, Json([Account(password: Password + "2")]));
        s = (await Until(monitor.Snapshot, l => l[0].State == "ok"))[0];
        await monitor.StopAsync(CancellationToken.None);
        Assert.Equal("ok", s.State);
    }

    [Fact]
    public async Task ARefusedPasswordIsNotTriedAgainWhenItsWidgetComesBack()
    {
        _imap.Password = "another";
        var store = Store(Json([Account()]));
        var monitor = Monitor(store);
        await monitor.StartAsync(CancellationToken.None);
        await Until(monitor.Snapshot, l => l[0].ErrorKind == "auth");
        Assert.Equal(1, _imap.Logins);

        // the widget's page turned off and on again: the account did not change, so the refusal stands
        Save(store, Json([Account()], pageEnabled: false));
        await Until(monitor.Snapshot, l => l[0].State == "off");
        Save(store, Json([Account()]));
        var s = (await Until(monitor.Snapshot, l => l[0].State == "error"))[0];
        await Task.Delay(500);
        await monitor.StopAsync(CancellationToken.None);
        Assert.Equal("auth", s.ErrorKind);
        Assert.Equal(1, _imap.Logins);
    }

    [Theory]
    [InlineData(new[] { "LOGIN", "PLAIN" }, "PLAIN")]
    [InlineData(new[] { "SCRAM-SHA-256" }, "SCRAM-SHA-256")] // a server with LOGINDISABLED keeps its only mechanism
    [InlineData(new[] { "XOAUTH2", "LOGIN" }, "LOGIN")]
    [InlineData(new[] { "CRAM-MD5" }, "CRAM-MD5")]
    [InlineData(new[] { "XOAUTH2" }, null)]
    [InlineData(new string[0], null)]
    public void ACountSignsInWithOneMechanismTheServerOffers(string[] offered, string? expected) =>
        Assert.Equal(expected, MailMonitor.OneMechanism(offered));

    [Fact]
    public async Task AServerThatOffersSaslGetsOneSignInAttempt()
    {
        _imap.Sasl = true;
        var ok = await MailMonitor.TestAsync(Normalized(Account()), CancellationToken.None, _imap.TrustOnlyMe);
        Assert.True(ok.Ok);
        Assert.Contains(_imap.Commands, c => c.Contains("AUTHENTICATE PLAIN", StringComparison.OrdinalIgnoreCase));

        _imap.Password = "another";
        var before = _imap.Logins;
        var refused = await MailMonitor.TestAsync(Normalized(Account()), CancellationToken.None, _imap.TrustOnlyMe);
        Assert.False(refused.Ok);
        Assert.Equal("auth", refused.ErrorKind); // so the monitor stops asking
        Assert.Equal(before + 1, _imap.Logins); // not PLAIN, then LOGIN, then the LOGIN command
    }

    // ---------------------------------------------------------------- the password

    [Fact]
    public async Task ThePasswordNeverReachesThePhoneTheSettingsPageOrTheLog()
    {
        _imap.Password = "wrong";
        var store = Store(Json([Account()]));
        var monitor = Monitor(store);
        await monitor.StartAsync(CancellationToken.None);
        await Until(monitor.Snapshot, l => l[0].State == "error");
        await monitor.StopAsync(CancellationToken.None);

        var cfg = store.Get();
        Assert.Equal(Password, cfg.Mail.Accounts[0].Password);
        var phone = JsonSerializer.Serialize(new { pub = cfg.ToPublic(), mail = monitor.Snapshot() });
        foreach (var secret in new[] { Password, User, "127.0.0.1" }) Assert.DoesNotContain(secret, phone);

        var settings = JsonSerializer.SerializeToNode(cfg, ConfigStore.WriteOpts)!.AsObject();
        MailConfig.Redact(settings);
        Assert.DoesNotContain(Password, settings.ToJsonString());
        Assert.True(settings["mail"]!["accounts"]![0]!["passwordSet"]!.GetValue<bool>());
        Assert.All(_log.Lines, l => { Assert.DoesNotContain(Password, l); Assert.DoesNotContain(User, l); });
    }

    [Fact]
    public void ASaveKeepsThePasswordOnlyForTheSameServerAndUser()
    {
        var stored = MailConfig.Normalized(new MailConfig { Accounts = [new() { Name = "Work", Host = "imap.example.test", Username = User, Password = Password }] });
        var same = new AgentConfig { Mail = new MailConfig { Accounts = [new() { Name = "Work", Host = "IMAP.example.test", Username = User }] } };
        Assert.True(MailConfig.KeepPasswords(same, stored));
        Assert.Equal(Password, same.Mail.Accounts[0].Password);

        var moved = new AgentConfig { Mail = new MailConfig { Accounts = [new() { Name = "Work", Host = "evil.example.test", Username = User }] } };
        Assert.False(MailConfig.KeepPasswords(moved, stored));
        Assert.Null(moved.Mail.Accounts[0].Password);

        var otherUser = new AgentConfig { Mail = new MailConfig { Accounts = [new() { Name = "Work", Host = "imap.example.test", Username = "you@example.test" }] } };
        Assert.False(MailConfig.KeepPasswords(otherUser, stored));
    }

    // ---------------------------------------------------------------- the rule and the phone's path

    [Fact]
    public void AReplacementThatCannotBeStoredKeepsTheSavedPassword()
    {
        var stored = MailConfig.Normalized(new MailConfig { Accounts = [new() { Name = "Work", Host = "imap.example.test", Username = User, Password = Password }] });
        foreach (var bad in new[] { "replacement\t", new string('x', 257) })
        {
            var proposed = new AgentConfig { Mail = new MailConfig { Accounts = [new() { Name = "Work", Host = "imap.example.test", Username = User, Password = bad }] } };
            Assert.True(MailConfig.KeepPasswords(proposed, stored));
            Assert.Equal(Password, MailConfig.Normalized(proposed.Mail).Accounts[0].Password);
        }
        // "" still removes it
        var removed = new AgentConfig { Mail = new MailConfig { Accounts = [new() { Name = "Work", Host = "imap.example.test", Username = User, Password = "" }] } };
        Assert.False(MailConfig.KeepPasswords(removed, stored));
    }

    [Fact]
    public void InboxIsCountedOnceWhateverItsCase()
    {
        Assert.Equal(["INBOX", "Clients"], MailConfig.FoldersOf(new MailAccount { Folders = "INBOX, inbox, Clients, Inbox" }));
        Assert.Equal(["Clients", "clients"], MailConfig.FoldersOf(new MailAccount { Folders = "Clients, clients" })); // other names keep their case
    }

    [Fact]
    public void AnAccountKeepsItsNameAndAnUnnamedOneIsNeverItsUserName()
    {
        static MailAccount A(string? name) => new() { Name = name, Host = "imap.example.test", Username = User };
        // "New" renamed to "Work": the account already called "Work 2" keeps its name, the renamed one gets "Work 3"
        var c = MailConfig.Normalized(new MailConfig { Accounts = [A("Work"), A("Work"), A("Work 2"), A(null)] });
        Assert.Equal(["Work", "Work 3", "Work 2", "Mail"], c.Accounts.Select(a => a.Name));
        c = MailConfig.Normalized(new MailConfig { Accounts = [A(null), A(null)] });
        Assert.Equal(["Mail", "Mail 2"], c.Accounts.Select(a => a.Name));
        Assert.DoesNotContain(c.Accounts, a => a.Name!.Contains('@'));
        // "," and "|" separate names in a widget's and a rule's list: a name cannot hold them
        c = MailConfig.Normalized(new MailConfig { Accounts = [A("Work|Home"), A("A, B"), A("Work  Mail")] });
        Assert.Equal(["Work Home", "A B", "Work  Mail"], c.Accounts.Select(a => a.Name)); // other spaces kept as typed
    }

    [Fact]
    public async Task TheRuleSeesTheUnreadCountOfTheAccountsItNames()
    {
        _imap.Unseen["INBOX"] = 2;
        var store = Store(Json([Account("Work"), Account("Home")], widget: false, rule: true));
        var monitor = Monitor(store);
        await monitor.StartAsync(CancellationToken.None);
        await Until(monitor.Snapshot, l => l.All(a => a.State == "ok"));
        Assert.Equal(4, monitor.Unread([]).Unread);
        Assert.Equal(2, monitor.Unread(["home"]).Unread);
        Assert.Equal(["Home"], monitor.Unread(["home"]).Accounts);
        Assert.Equal(0, monitor.Unread(["other"]).Unread);
        await monitor.StopAsync(CancellationToken.None);
        Assert.Equal(0, monitor.Unread([]).Unread); // stopped: nothing counted is kept
    }

    [Fact]
    public void ThePhoneMayReadTheCountsButNotTestAnAccount()
    {
        Assert.True(Lan.AllowedOverLan(new PathString("/api/mail")));
        Assert.False(Lan.AllowedOverLan(new PathString("/api/mail/test")));
    }

    private static MailAccount? Normalized(object account) =>
        MailConfig.Normalized(JsonSerializer.Deserialize<MailAccount>(JsonSerializer.Serialize(account), ConfigStore.ReadOpts)!);

    // ---------------------------------------------------------------- an in-process IMAP server

    /// <summary>
    /// Just enough IMAP4rev1 for the monitor: a greeting, CAPABILITY, STARTTLS, LOGIN, LIST, STATUS … (UNSEEN) and LOGOUT,
    /// over TLS with a certificate of its own. Every command is recorded; anything else is answered BAD.
    /// </summary>
    private sealed class FakeImap : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly X509Certificate2 _cert = MakeCert();
        private readonly bool _implicitTls, _startTls;
        private readonly List<string> _commands = [];
        private int _connections, _logins;
        public readonly Dictionary<string, int> Unseen = new(StringComparer.OrdinalIgnoreCase) { ["INBOX"] = 0, ["Archive"] = 0 };
        public string Password = MailMonitorTests.Password;
        /// <summary>Offer AUTH=PLAIN and AUTH=LOGIN once secure, as most real servers do.</summary>
        public bool Sasl;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public int Connections => Volatile.Read(ref _connections);
        public int Logins => Volatile.Read(ref _logins);
        public IReadOnlyList<string> Commands { get { lock (_commands) return _commands.ToList(); } }

        public FakeImap(bool implicitTls = true, bool startTls = false)
        {
            (_implicitTls, _startTls) = (implicitTls, startTls);
            _listener.Start();
            _ = Task.Run(Accept);
        }

        /// <summary>Accepts this server's own certificate only, so a test still goes through a real TLS handshake.</summary>
        public bool TrustOnlyMe(object sender, X509Certificate? cert, X509Chain? chain, SslPolicyErrors errors) =>
            cert is not null && cert.GetCertHashString() == _cert.GetCertHashString();

        private static X509Certificate2 MakeCert()
        {
            using var key = RSA.Create(2048);
            var req = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pkcs12), null);
        }

        private async Task Accept()
        {
            while (true)
            {
                TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync(); } catch { return; }
                Interlocked.Increment(ref _connections);
                _ = Task.Run(() => Serve(c));
            }
        }

        private async Task Serve(TcpClient c)
        {
            using var _ = c;
            Stream stream = c.GetStream();
            try
            {
                if (_implicitTls) stream = await Tls(stream);
                var caps = "IMAP4rev1" + (_startTls && !_implicitTls ? " STARTTLS" : "");
                var secureCaps = "IMAP4rev1" + (Sasl ? " AUTH=PLAIN AUTH=LOGIN" : "");
                var (reader, writer) = Wrap(stream);
                await writer.WriteAsync($"* OK [CAPABILITY {(_implicitTls ? secureCaps : caps)}] fake ready\r\n");
                var secure = _implicitTls;
                while (await reader.ReadLineAsync() is { } line)
                {
                    lock (_commands) _commands.Add(line);
                    var parts = line.Split(' ', 3);
                    if (parts.Length < 2) continue;
                    var (tag, verb, rest) = (parts[0], parts[1].ToUpperInvariant(), parts.Length > 2 ? parts[2] : "");
                    switch (verb)
                    {
                        case "CAPABILITY":
                            await writer.WriteAsync($"* CAPABILITY {(secure ? secureCaps : caps)}\r\n{tag} OK done\r\n");
                            break;
                        case "STARTTLS" when _startTls && !secure:
                            await writer.WriteAsync($"{tag} OK begin TLS\r\n");
                            stream = await Tls(stream);
                            (reader, writer) = Wrap(stream);
                            secure = true;
                            break;
                        case "LOGIN":
                            Interlocked.Increment(ref _logins);
                            var args = Regex.Matches(rest, "\"((?:[^\"\\\\]|\\\\.)*)\"|(\\S+)").Select(m => m.Groups[1].Success ? Regex.Unescape(m.Groups[1].Value) : m.Groups[2].Value).ToList();
                            await writer.WriteAsync(args.Count == 2 && args[0] == User && args[1] == Password
                                ? $"{tag} OK [CAPABILITY IMAP4rev1] logged in\r\n" : $"{tag} NO [AUTHENTICATIONFAILED] invalid credentials\r\n");
                            break;
                        case "AUTHENTICATE" when Sasl:
                        {
                            // every mechanism counts as a sign-in attempt; only PLAIN with the right password succeeds
                            Interlocked.Increment(ref _logins);
                            var mech = rest.Split(' ')[0].ToUpperInvariant();
                            var initial = rest.Contains(' ') ? rest[(rest.IndexOf(' ') + 1)..] : null;
                            if (initial is null)
                            {
                                await writer.WriteAsync("+ \r\n");
                                initial = await reader.ReadLineAsync() ?? "";
                            }
                            var ok = false;
                            if (mech == "PLAIN")
                            {
                                try
                                {
                                    var f = Encoding.UTF8.GetString(Convert.FromBase64String(initial)).Split('\0');
                                    ok = f.Length == 3 && f[1] == User && f[2] == Password;
                                }
                                catch (FormatException) { }
                            }
                            await writer.WriteAsync(ok ? $"{tag} OK [CAPABILITY IMAP4rev1] logged in\r\n" : $"{tag} NO [AUTHENTICATIONFAILED] invalid credentials\r\n");
                            break;
                        }
                        case "LIST":
                            var name = Regex.Match(rest, "(?:\"([^\"]*)\"|(\\S+))\\s*$") is { Success: true } m ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) : "";
                            if (name.Length == 0) await writer.WriteAsync("* LIST (\\Noselect) \"/\" \"\"\r\n");
                            else if (Unseen.ContainsKey(name)) await writer.WriteAsync($"* LIST (\\HasNoChildren) \"/\" {Unseen.Keys.First(k => k.Equals(name, StringComparison.OrdinalIgnoreCase))}\r\n");
                            await writer.WriteAsync($"{tag} OK list done\r\n");
                            break;
                        case "STATUS":
                            var folder = rest.Split(' ')[0].Trim('"');
                            await writer.WriteAsync(Unseen.TryGetValue(folder, out var n)
                                ? $"* STATUS {folder} (UNSEEN {n})\r\n{tag} OK status done\r\n" : $"{tag} NO no such folder\r\n");
                            break;
                        case "NOOP":
                            await writer.WriteAsync($"{tag} OK\r\n");
                            break;
                        case "LOGOUT":
                            await writer.WriteAsync($"* BYE\r\n{tag} OK bye\r\n");
                            return;
                        default:
                            await writer.WriteAsync($"{tag} BAD not here\r\n");
                            break;
                    }
                }
            }
            catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException or ObjectDisposedException) { }
        }

        private async Task<Stream> Tls(Stream inner)
        {
            var ssl = new SslStream(inner, leaveInnerStreamOpen: true);
            await ssl.AuthenticateAsServerAsync(_cert);
            return ssl;
        }

        private static (StreamReader, StreamWriter) Wrap(Stream s) =>
            (new StreamReader(s, new UTF8Encoding(false), false, 1024, leaveOpen: true), new StreamWriter(s, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true, NewLine = "\r\n" });

        public void Dispose()
        {
            _listener.Stop();
            _cert.Dispose();
        }
    }
}
