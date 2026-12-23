using Element.Services.Identity.Core.Application;
using Element.Services.Identity.Core.Application.Ports;
using Element.Services.Identity.Core.Entities;

namespace Element.Services.UnitTests.Identity;

/// <summary>
/// The use cases of identity-service on ports that live in memory. <see cref="Journal"/> keeps the steps whose
/// order matters (lock, commit, telling the gateway), and what may only be decided under the account lock
/// throws without it. How the real adapters keep these promises is the business of the integration tests.
/// </summary>
internal sealed class IdentityWorld
{
    public const string Password = "Password1!";
    public static readonly DateTime Start = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    public static readonly SessionLifetimes Lifetimes = new(TimeSpan.FromDays(14), TimeSpan.FromDays(90));
    public static readonly RenewalKey RenewalKey = RenewalKey.DerivedFrom("the secret of this service");

    public IdentityWorld()
    {
        Accounts = new FakeAccounts(this);
        Sessions = new FakeSessions(this);
        Keys = new FakeApiKeys(this);
        Webhooks = new FakeWebhooks(this);
        Learning = new FakeLearning(this);
        Erasures = new FakeErasures(this);
        Gateway = new FakeGateway(this);
        Mail = new FakeMail();
        Captcha = new FakeCaptcha();
        Transactions = new FakeTransactions(this);

        var access = new AccountAccess(Sessions, Keys, Webhooks, Gateway);
        var mails = new AccountMails("https://web.example/");
        SessionService = new SessionService(Sessions, Accounts, new FakeAccessTokens(), Gateway, Transactions, Lifetimes, RenewalKey, Clock);
        SignInService = new SignInService(Captcha, Accounts, Accounts, SessionService, Transactions);
        PasswordService = new PasswordService(Accounts, Accounts, access, Mail, Mail, mails, Transactions, Clock);
        EmailVerificationService = new EmailVerificationService(Accounts, Accounts, Mail, Mail, mails, Transactions, Clock);
        ApiKeyService = new ApiKeyService(Keys, Accounts, Gateway, Transactions, Clock);
        WebhookService = new WebhookService(Webhooks, Accounts, Transactions, Clock);
        AccountErasureService = new AccountErasureService(Accounts, Accounts, access, Erasures, Erasures, Transactions, Clock);
        AccountService = new AccountService(Accounts, Captcha, Mail, Clock);
        AccountExportService = new AccountExportService(Accounts, Learning, Keys, Webhooks, Clock);
    }

    public ManualClock Clock { get; } = new(Start);
    public List<string> Journal { get; } = [];

    /// <summary>True between locking an account and the end of the transaction.</summary>
    public bool AccountIsLocked { get; set; }

    public FakeAccounts Accounts { get; }
    public FakeSessions Sessions { get; }
    public FakeApiKeys Keys { get; }
    public FakeWebhooks Webhooks { get; }
    public FakeLearning Learning { get; }
    public FakeErasures Erasures { get; }
    public FakeGateway Gateway { get; }
    public FakeMail Mail { get; }
    public FakeCaptcha Captcha { get; }
    public FakeTransactions Transactions { get; }

    public SignInService SignInService { get; }
    public SessionService SessionService { get; }
    public PasswordService PasswordService { get; }
    public EmailVerificationService EmailVerificationService { get; }
    public ApiKeyService ApiKeyService { get; }
    public WebhookService WebhookService { get; }
    public AccountErasureService AccountErasureService { get; }
    public AccountService AccountService { get; }
    public AccountExportService AccountExportService { get; }

    public LearningService LearningService(LearningCatalogue catalogue) => new(Learning, Accounts, catalogue, Transactions);

    public void MustHoldTheAccountLock()
    {
        if (!AccountIsLocked)
        {
            throw new InvalidOperationException("This is decided from what other requests can change: lock the account first.");
        }
    }

    internal sealed class ManualClock(DateTime start) : TimeProvider
    {
        public DateTime Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    internal sealed class FakeTransactions(IdentityWorld world) : ITransactions
    {
        public Task<ITransaction> BeginAsync(CancellationToken ct = default)
        {
            world.Journal.Add("begin");
            return Task.FromResult<ITransaction>(new Transaction(world));
        }

        private sealed class Transaction(IdentityWorld world) : ITransaction
        {
            private bool _committed;

            public Task CommitAsync(CancellationToken ct = default)
            {
                _committed = true;
                world.AccountIsLocked = false;
                world.Journal.Add("commit");
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync()
            {
                if (!_committed)
                {
                    world.AccountIsLocked = false;
                    world.Journal.Add("rollback");
                }

                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>Accounts whose reset and verification tokens are "reset-" and "verify-" plus the account id.</summary>
    internal sealed class FakeAccounts(IdentityWorld world) : IAccounts, IAccountPasswords, IEmailConfirmation
    {
        private const int AllowedAttempts = 5;
        private readonly Dictionary<Guid, string> _passwords = [];

        public Dictionary<Guid, Account> Stored { get; } = [];
        public int WrongAttempts { get; private set; }
        public int ComparedWithNothing { get; private set; }

        /// <summary>Passwords compared before a transaction began.</summary>
        public List<string> ComparedAhead { get; } = [];
        public bool DeleteFails { get; set; }

        /// <summary>Runs when the account is locked: what another request did while this one waited.</summary>
        public Action? WhileWaitingForTheLock { get; set; }

        public Account Add(string email = "ada@example.test", bool confirmed = false)
        {
            var account = new Account(Guid.NewGuid(), email, "Ada", "Lovelace", confirmed, Start, "stamp-1");
            Stored[account.Id] = account;
            _passwords[account.Id] = Password;
            return account;
        }

        public Task<Account?> FindAsync(Guid userId) => Task.FromResult(Stored.GetValueOrDefault(userId));

        public Task<Account?> FindByEmailAsync(string email) =>
            Task.FromResult(Stored.Values.FirstOrDefault(account => account.Email.Equals(email, StringComparison.OrdinalIgnoreCase)));

        public Task<Account?> LockAsync(Guid userId)
        {
            WhileWaitingForTheLock?.Invoke();
            world.AccountIsLocked = Stored.ContainsKey(userId);
            world.Journal.Add("lock");
            return FindAsync(userId);
        }

        public Task<IReadOnlyList<AccountError>> CreateAsync(NewAccount account, string password)
        {
            if (Stored.Values.Any(existing => existing.Email == account.Email))
            {
                return Task.FromResult<IReadOnlyList<AccountError>>([new AccountError("DuplicateEmail", "taken")]);
            }

            var stored = Add(account.Email);
            Stored[stored.Id] = stored with { CreatedAt = account.CreatedAt };
            return Task.FromResult<IReadOnlyList<AccountError>>([]);
        }

        public Task<bool> DeleteAsync(Guid userId)
        {
            world.MustHoldTheAccountLock();
            return Task.FromResult(!DeleteFails && Stored.Remove(userId));
        }

        public Task CompareAheadAsync(Guid userId, string password)
        {
            if (world.AccountIsLocked || world.Journal.LastOrDefault() is "begin")
            {
                throw new InvalidOperationException("Comparing takes long: do it before the transaction, not in it.");
            }

            ComparedAhead.Add(password);
            return Task.CompletedTask;
        }

        public Task<PasswordCheck> CheckAsync(Guid userId, string password)
        {
            world.MustHoldTheAccountLock();
            if (WrongAttempts >= AllowedAttempts)
            {
                return Task.FromResult(PasswordCheck.LockedOut);
            }

            if (_passwords[userId] == password)
            {
                WrongAttempts = 0;
                return Task.FromResult(PasswordCheck.Correct);
            }

            return Task.FromResult(++WrongAttempts >= AllowedAttempts ? PasswordCheck.LockedOut : PasswordCheck.Wrong);
        }

        public void CompareWithNothing(string password) => ComparedWithNothing++;

        public Task<bool> ChangeAsync(Guid userId, string currentPassword, string newPassword)
        {
            world.MustHoldTheAccountLock();
            return Task.FromResult(newPassword.Length >= 10 && SetPassword(userId, newPassword));
        }

        public Task<bool> ResetAsync(Guid userId, string resetToken, string newPassword)
        {
            world.MustHoldTheAccountLock();
            return Task.FromResult(resetToken == $"reset-{userId}" && SetPassword(userId, newPassword));
        }

        public Task<string> NewResetTokenAsync(Guid userId) => Task.FromResult($"reset-{userId}");

        public Task<string> NewTokenAsync(Guid userId) => Task.FromResult($"verify-{userId}");

        public Task<bool> ConfirmAsync(Guid userId, string token)
        {
            world.MustHoldTheAccountLock();
            Stored[userId] = Stored[userId] with { EmailConfirmed = token == $"verify-{userId}" };
            return Task.FromResult(Stored[userId].EmailConfirmed);
        }

        public bool SetPassword(Guid userId, string password)
        {
            _passwords[userId] = password;
            Stored[userId] = Stored[userId] with { SecurityStamp = $"stamp-of-{password}" };
            WrongAttempts = 0;
            return true;
        }
    }

    internal sealed class FakeSessions(IdentityWorld world) : ISessionRepository
    {
        public List<UserSession> Open { get; } = [];
        public List<EndedSession> Owed { get; } = [];

        public void Add(UserSession session)
        {
            world.MustHoldTheAccountLock();
            Open.Add(session);
        }

        public Task<UserSession?> LockByTokenAsync(RefreshToken token)
        {
            world.Journal.Add("lock session");
            return Task.FromResult(Open.FirstOrDefault(session => Has(session, token)));
        }

        public Task<bool> IsOpenAsync(Guid sessionId, Guid userId, DateTime now) =>
            Task.FromResult(Open.Any(session => session.Id == sessionId && session.UserId == userId && session.IsOpen(now)));

        public Task RemoveExpiredAsync(Guid userId, DateTime now)
        {
            world.MustHoldTheAccountLock();
            Open.RemoveAll(session => session.UserId == userId && !session.IsOpen(now));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Guid>> EndLongestUnusedAsync(Guid userId, int keep, DateTime now)
        {
            world.MustHoldTheAccountLock();
            var crowdedOut = Open.Where(session => session.UserId == userId).OrderByDescending(session => session.RotatedAt).Skip(keep).ToList();
            return EndAsync(crowdedOut.Contains, now);
        }

        public Task<IReadOnlyList<Guid>> EndByTokenAsync(RefreshToken token, DateTime now) => EndAsync(session => Has(session, token), now);

        public Task<IReadOnlyList<Guid>> EndByIdAsync(Guid sessionId, DateTime now) => EndAsync(session => session.Id == sessionId, now);

        public Task<IReadOnlyList<Guid>> EndAllAsync(Guid userId, DateTime now)
        {
            world.MustHoldTheAccountLock();
            return EndAsync(session => session.UserId == userId, now);
        }

        public Task<IReadOnlyList<EndedSession>> ListOwedMarksAsync(int limit) =>
            Task.FromResult<IReadOnlyList<EndedSession>>([.. Owed.OrderBy(ended => ended.EndedAt).Take(limit)]);

        public Task ForgetMarksAsync(IReadOnlyCollection<Guid> sessionIds)
        {
            Owed.RemoveAll(ended => sessionIds.Contains(ended.SessionId));
            return Task.CompletedTask;
        }

        private static bool Has(UserSession session, RefreshToken token) =>
            session.TokenHash == token.Hash || session.PreviousTokenHash == token.Hash || session.FamilyHash == token.FamilyHash;

        private Task<IReadOnlyList<Guid>> EndAsync(Func<UserSession, bool> which, DateTime now)
        {
            var ended = Open.Where(which).ToList();
            Open.RemoveAll(ended.Contains);
            Owed.AddRange(ended.Select(session => EndedSession.At(session.Id, now)));
            return Task.FromResult<IReadOnlyList<Guid>>([.. ended.Select(session => session.Id)]);
        }
    }

    internal sealed class FakeApiKeys(IdentityWorld world) : IApiKeyRepository
    {
        public List<ApiKey> Stored { get; } = [];

        public (string RawKey, ApiKey Key) Store(Guid userId, DateTime? createdAt = null)
        {
            var issued = ApiKey.Issue(userId, "test", 10, createdAt ?? Start);
            Stored.Add(issued.Key);
            return issued;
        }

        public Task<int> CountActiveAsync(Guid userId)
        {
            world.MustHoldTheAccountLock();
            return Task.FromResult(Stored.Count(key => key.UserId == userId && key.IsActive));
        }

        public Task<IReadOnlyList<ApiKey>> ListActiveAsync(Guid userId)
        {
            world.MustHoldTheAccountLock();
            return Task.FromResult<IReadOnlyList<ApiKey>>([.. Stored.Where(key => key.UserId == userId && key.IsActive)]);
        }

        public Task<ApiKey?> FindAsync(Guid userId, Guid keyId)
        {
            world.MustHoldTheAccountLock();
            return Task.FromResult(Stored.FirstOrDefault(key => key.Id == keyId && key.UserId == userId));
        }

        public void Add(ApiKey key) => Stored.Add(key);

        public Task PruneRevokedAsync(Guid userId, int keep)
        {
            var old = Stored.Where(key => key.UserId == userId && !key.IsActive).OrderByDescending(key => key.CreatedAt).Skip(keep).ToList();
            Stored.RemoveAll(old.Contains);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<ApiKey>> ListAsync(Guid userId) =>
            Task.FromResult<IReadOnlyList<ApiKey>>([.. Stored.Where(key => key.UserId == userId).OrderByDescending(key => key.CreatedAt)]);

        public Task<ApiKey?> FindActiveAsync(SecretHash keyHash) =>
            Task.FromResult(Stored.FirstOrDefault(key => key.KeyHash == keyHash && key.IsActive));
    }

    internal sealed record PageAsked(string? EventName, Guid? CustomerId, Guid? After, int Limit);

    internal sealed class FakeWebhooks(IdentityWorld world) : IWebhookRepository
    {
        public List<WebhookSubscription> Stored { get; } = [];

        /// <summary>What the last page was asked for.</summary>
        public PageAsked? Asked { get; private set; }

        public Task<int> CountActiveAsync(Guid userId)
        {
            world.MustHoldTheAccountLock();
            return Task.FromResult(Stored.Count(subscription => subscription.UserId == userId));
        }

        public void Add(WebhookSubscription subscription) => Stored.Add(subscription);

        public Task<IReadOnlyList<WebhookSubscription>> ListAsync(Guid userId) =>
            Task.FromResult<IReadOnlyList<WebhookSubscription>>([.. Stored.Where(subscription => subscription.UserId == userId)]);

        public Task<bool> RemoveAsync(Guid userId, Guid subscriptionId) =>
            Task.FromResult(Stored.RemoveAll(subscription => subscription.UserId == userId && subscription.Id == subscriptionId) > 0);

        public Task RemoveAllAsync(Guid userId)
        {
            world.MustHoldTheAccountLock();
            Stored.RemoveAll(subscription => subscription.UserId == userId);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<WebhookSubscription>> PageAsync(string? eventName, Guid? customerId, Guid? after, int limit)
        {
            Asked = new PageAsked(eventName, customerId, after, limit);
            return Task.FromResult<IReadOnlyList<WebhookSubscription>>(Stored);
        }
    }

    internal sealed class FakeLearning(IdentityWorld world) : ILearningRepository
    {
        public List<string> Achievements { get; } = [];

        public Task<IReadOnlyList<string>> AchievementsOfAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([.. Achievements]);

        public Task AddAsync(Guid userId, IReadOnlyCollection<string> achievements, CancellationToken ct = default)
        {
            world.MustHoldTheAccountLock();
            Achievements.AddRange(achievements);
            return Task.CompletedTask;
        }
    }

    internal sealed class FakeErasures(IdentityWorld world) : IErasureRepository, IDeletionAnnouncer
    {
        public List<AccountErasure> Stored { get; } = [];
        public List<Guid> Announced { get; } = [];
        public DateTime? PurgedBefore { get; private set; }

        public void Add(AccountErasure erasure) => Stored.Add(erasure);

        public Task<IReadOnlyList<AccountErasure>> LockWithoutFollowUpAsync(DateTime deletedBefore, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AccountErasure>>(
                [.. Stored.Where(erasure => erasure.FollowUpSentAt is null && erasure.DeletedAt <= deletedBefore).Take(limit)]);

        public Task PurgeAsync(DateTime followedUpBefore, CancellationToken ct)
        {
            PurgedBefore = followedUpBefore;
            return Task.CompletedTask;
        }

        public Task AnnounceAsync(AccountErasure erasure, CancellationToken ct = default)
        {
            world.Journal.Add("announce");
            Announced.Add(erasure.UserId);
            return Task.CompletedTask;
        }
    }

    internal sealed class FakeGateway(IdentityWorld world) : IGatewayKeyCache
    {
        public List<SecretHash> RevokedKeys { get; } = [];
        public List<Guid> EndedSessions { get; } = [];
        public bool RedisIsAway { get; set; }
        public TimeSpan EndedMarkLifetime => TimeSpan.FromMinutes(17);

        public Task MarkRevokedAsync(IReadOnlyCollection<SecretHash> keyHashes)
        {
            if (keyHashes.Count > 0)
            {
                world.Journal.Add("mark keys");
                RevokedKeys.AddRange(keyHashes);
            }

            return Task.CompletedTask;
        }

        public Task<bool> MarkSessionsEndedAsync(IReadOnlyCollection<Guid> sessionIds)
        {
            if (RedisIsAway)
            {
                return Task.FromResult(false);
            }

            if (sessionIds.Count > 0)
            {
                world.Journal.Add("mark sessions");
                EndedSessions.AddRange(sessionIds);
            }

            return Task.FromResult(true);
        }
    }

    internal sealed class FakeAccessTokens : IAccessTokens
    {
        public TimeSpan Lifetime => TimeSpan.FromMinutes(15);

        public string Issue(Account account, Guid sessionId) => $"access:{account.Id}:{account.SecurityStamp}:{sessionId}";
    }

    internal sealed class FakeMail : IAccountMailer, IMailSlots
    {
        private readonly Dictionary<(Guid, AccountMailPurpose), DateTime> _lastSent = [];

        public bool Enabled { get; set; } = true;
        public List<AccountMail> WaitedFor { get; } = [];
        public List<AccountMail> InBackground { get; } = [];

        /// <summary>False: the SMTP server is away or refuses.</summary>
        public bool Takes { get; set; } = true;

        public Task<bool> SendAsync(AccountMail mail, CancellationToken ct)
        {
            if (Takes)
            {
                WaitedFor.Add(mail);
            }

            return Task.FromResult(Takes);
        }

        public void SendInBackground(AccountMail mail) => InBackground.Add(mail);

        public Task<bool> TryClaimAsync(Guid userId, AccountMailPurpose purpose, DateTime now, DateTime unlessSentAfter)
        {
            var free = !_lastSent.TryGetValue((userId, purpose), out var last) || last < unlessSentAfter;
            if (free)
            {
                _lastSent[(userId, purpose)] = now;
            }

            return Task.FromResult(free);
        }

        public Task GiveBackAsync(Guid userId, AccountMailPurpose purpose, DateTime claimedAt)
        {
            if (_lastSent.TryGetValue((userId, purpose), out var last) && last == claimedAt)
            {
                _lastSent.Remove((userId, purpose));
            }

            return Task.CompletedTask;
        }
    }

    internal sealed class FakeCaptcha : ICaptchaVerifier
    {
        public bool Enabled { get; set; }

        public Task<bool> VerifyAsync(string? token, CancellationToken ct = default) => Task.FromResult(!Enabled || token == "human");
    }
}
