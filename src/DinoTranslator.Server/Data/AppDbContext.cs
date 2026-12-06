using DinoTranslator.Shared.Social;
using Microsoft.EntityFrameworkCore;

namespace DinoTranslator.Server.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<Group> Groups => Set<Group>();

    public DbSet<GroupMember> GroupMembers => Set<GroupMember>();

    public DbSet<Channel> Channels => Set<Channel>();

    public DbSet<Message> Messages => Set<Message>();

    public DbSet<GroupInvite> GroupInvites => Set<GroupInvite>();

    public DbSet<Friendship> Friendships => Set<Friendship>();

    public DbSet<Block> Blocks => Set<Block>();

    public DbSet<MessageReaction> MessageReactions => Set<MessageReaction>();

    public DbSet<MessageMention> MessageMentions => Set<MessageMention>();

    public DbSet<GlossaryTerm> GlossaryTerms => Set<GlossaryTerm>();

    public DbSet<UserPreferenceRecord> UserPreferences => Set<UserPreferenceRecord>();

    public DbSet<ChannelReadMark> ChannelReads => Set<ChannelReadMark>();

    public DbSet<Attachment> Attachments => Set<Attachment>();

    public DbSet<AssistantUsage> AssistantUsage => Set<AssistantUsage>();

    public DbSet<AssistantCreditGrant> AssistantCreditGrants => Set<AssistantCreditGrant>();

    public DbSet<AssistantConsentRecord> AssistantConsents => Set<AssistantConsentRecord>();

    public DbSet<AssistantProfile> AssistantProfiles => Set<AssistantProfile>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(user =>
        {
            user.HasIndex(u => u.UserName).IsUnique();
            user.Property(u => u.UserName).HasMaxLength(32);
            user.Property(u => u.DisplayName).HasMaxLength(64);
            user.Property(u => u.Language).HasMaxLength(8);
            user.Property(u => u.PasswordHash).HasMaxLength(512);
        });

        modelBuilder.Entity<RefreshToken>(token =>
        {
            token.HasIndex(t => t.TokenHash).IsUnique();
            token.HasIndex(t => t.SessionId);
            token.Property(t => t.TokenHash).HasMaxLength(32);
            token.HasOne(t => t.User).WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Group>(group =>
        {
            group.Property(g => g.Name).HasMaxLength(64);
            group.HasIndex(g => g.OwnerId);
        });

        modelBuilder.Entity<GroupMember>(member =>
        {
            member.HasKey(m => new { m.GroupId, m.UserId });
            member.HasIndex(m => m.UserId);
            member.HasOne<Group>().WithMany().HasForeignKey(m => m.GroupId).OnDelete(DeleteBehavior.Cascade);
            member.HasOne(m => m.User).WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Channel>(channel =>
        {
            channel.Property(c => c.Name).HasMaxLength(64);
            channel.HasIndex(c => c.GroupId);
            channel.HasIndex(c => new { c.DirectLowId, c.DirectHighId }).IsUnique();
            channel.HasIndex(c => c.DirectHighId);
            channel.HasOne<Group>().WithMany().HasForeignKey(c => c.GroupId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Message>(message =>
        {
            // Id crescente gerado pelo banco: ordem de chegada e paginação por "antes de".
            message.Property(m => m.Id).ValueGeneratedOnAdd();
            message.Property(m => m.Content).HasMaxLength(4000);
            message.Property(m => m.Language).HasMaxLength(8);
            message.HasIndex(m => new { m.ChannelId, m.Id });
            message.HasIndex(m => m.AuthorId);
            message.HasIndex(m => new { m.ChannelId, m.PinnedAtUtc });
            message.HasOne<Channel>().WithMany().HasForeignKey(m => m.ChannelId).OnDelete(DeleteBehavior.Cascade);
            message.HasOne(m => m.Author).WithMany().HasForeignKey(m => m.AuthorId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MessageReaction>(reaction =>
        {
            reaction.HasKey(r => new { r.MessageId, r.UserId, r.Emoji });
            reaction.Property(r => r.Emoji).HasMaxLength(16);
            reaction.HasOne<Message>().WithMany().HasForeignKey(r => r.MessageId).OnDelete(DeleteBehavior.Cascade);
            reaction.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MessageMention>(mention =>
        {
            mention.HasKey(m => new { m.MessageId, m.UserId });
            mention.HasIndex(m => m.UserId);
            mention.HasOne<Message>().WithMany().HasForeignKey(m => m.MessageId).OnDelete(DeleteBehavior.Cascade);
            mention.HasOne<User>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserPreferenceRecord>(preferences =>
        {
            preferences.HasKey(p => p.UserId);
            preferences.Property(p => p.Json).HasMaxLength(PreferenceLimits.MaxBytes);
            preferences.HasOne<User>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ChannelReadMark>(read =>
        {
            read.HasKey(r => new { r.UserId, r.ChannelId });
            read.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
            read.HasOne<Channel>().WithMany().HasForeignKey(r => r.ChannelId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Attachment>(attachment =>
        {
            attachment.Property(a => a.FileName).HasMaxLength(AttachmentLimits.MaxFileNameLength);
            attachment.Property(a => a.ContentType).HasMaxLength(64);
            attachment.HasIndex(a => a.OwnerId);
            attachment.HasIndex(a => new { a.MessageId, a.CreatedAtUtc });
            attachment.HasOne<User>().WithMany().HasForeignKey(a => a.OwnerId).OnDelete(DeleteBehavior.Cascade);
            attachment.HasOne<Channel>().WithMany().HasForeignKey(a => a.ChannelId).OnDelete(DeleteBehavior.Cascade);
            attachment.HasOne(a => a.Message).WithMany().HasForeignKey(a => a.MessageId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<GlossaryTerm>(term =>
        {
            term.Property(t => t.Id).ValueGeneratedOnAdd();
            term.Property(t => t.Term).HasMaxLength(GlossaryLimits.MaxTermLength);
            term.Property(t => t.Translation).HasMaxLength(GlossaryLimits.MaxTermLength);
            term.Property(t => t.Language).HasMaxLength(8);
            term.HasIndex(t => t.OwnerId);
            term.HasIndex(t => t.GroupId);
            term.HasOne<User>().WithMany().HasForeignKey(t => t.OwnerId).OnDelete(DeleteBehavior.Cascade);
            term.HasOne<Group>().WithMany().HasForeignKey(t => t.GroupId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<GroupInvite>(invite =>
        {
            invite.HasKey(i => i.Code);
            invite.Property(i => i.Code).HasMaxLength(16);
            invite.HasIndex(i => i.GroupId);
            invite.HasOne<Group>().WithMany().HasForeignKey(i => i.GroupId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AssistantUsage>(usage =>
        {
            usage.Property(u => u.Id).ValueGeneratedOnAdd();
            usage.Property(u => u.Feature).HasMaxLength(24);
            usage.Property(u => u.Model).HasMaxLength(64);
            usage.HasIndex(u => new { u.UserId, u.CreatedAtUtc });
            usage.HasOne<User>().WithMany().HasForeignKey(u => u.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AssistantCreditGrant>(grant =>
        {
            grant.Property(g => g.Id).ValueGeneratedOnAdd();
            grant.HasIndex(g => new { g.UserId, g.PeriodStartUtc });
            grant.HasOne<User>().WithMany().HasForeignKey(g => g.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AssistantConsentRecord>(consent =>
        {
            consent.Property(c => c.Id).ValueGeneratedOnAdd();
            consent.HasIndex(c => new { c.UserId, c.Id });
            consent.HasOne<User>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AssistantProfile>(profile =>
        {
            profile.HasKey(p => p.UserId);
            profile.Property(p => p.Json).HasMaxLength(8192);
            profile.HasOne<User>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Friendship>(friendship =>
        {
            friendship.HasKey(f => new { f.LowId, f.HighId });
            friendship.HasIndex(f => f.HighId);
            friendship.HasOne<User>().WithMany().HasForeignKey(f => f.LowId).OnDelete(DeleteBehavior.Cascade);
            friendship.HasOne<User>().WithMany().HasForeignKey(f => f.HighId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Block>(block =>
        {
            block.HasKey(b => new { b.UserId, b.BlockedId });
            block.HasIndex(b => b.BlockedId);
            block.HasOne<User>().WithMany().HasForeignKey(b => b.UserId).OnDelete(DeleteBehavior.Cascade);
            block.HasOne<User>().WithMany().HasForeignKey(b => b.BlockedId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
