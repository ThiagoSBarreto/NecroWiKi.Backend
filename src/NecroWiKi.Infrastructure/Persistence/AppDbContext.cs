using Microsoft.EntityFrameworkCore;

namespace NecroWiKi.Infrastructure.Persistence
{
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
        {

        }

        public DbSet<SaveStateUser> SaveStateUsers => Set<SaveStateUser>();
        public DbSet<Account> PortalAccounts => Set<Account>();
        public DbSet<Post> Posts => Set<Post>();
        public DbSet<PostVote> PostVotes => Set<PostVote>();
        public DbSet<PostComments> PostComments => Set<PostComments>();
        public DbSet<CommentsReply> CommentsReplies => Set<CommentsReply>();
        public DbSet<CommentVote> CommentVotes => Set<CommentVote>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

            modelBuilder.Entity<Account>(entity =>
            {
                entity.ToTable("ACCOUNTS");
                entity.HasKey(account => account.Id);
                entity.Property(account => account.Id).HasColumnName("ID").HasColumnType("int(11)");
                entity.Property(account => account.UserName).HasColumnName("USERNAME").HasMaxLength(32).IsRequired();
                entity.Property(account => account.Password).HasColumnName("PASSWORD").HasMaxLength(255).IsRequired();
                entity.Property(account => account.Role).HasColumnName("ROLE").HasMaxLength(16).IsRequired();
            });

            modelBuilder.Entity<SaveStateUser>(entity =>
            {
                entity.ToTable("SAVE_STATE");
                entity.HasKey(user => user.Id);
                entity.Property(user => user.Id).HasColumnName("ID").HasColumnType("int(11)");
                entity.Property(user => user.UserId).HasColumnName("UserId").HasColumnType("int(11)");
                entity.HasOne(user => user.Account).WithMany().HasForeignKey(user => user.UserId);
            });

            modelBuilder.Entity<Post>(entity =>
            {
                entity.ToTable("POSTS");
                entity.HasKey(post => post.PostId);
                entity.Property(post => post.PostId).HasColumnName("POST_ID");
                entity.Property(post => post.UserId).HasColumnName("USER_ID");
                entity.Property(post => post.CreatedAt).HasColumnName("CREATED_AT");
                entity.Property(post => post.UpdatedAt).HasColumnName("UPDATED_AT");
            });

            modelBuilder.Entity<PostVote>(entity =>
            {
                entity.ToTable("POST_VOTES");
                entity.HasKey(vote => new { vote.PostId, vote.UserId });
                entity.Property(vote => vote.PostId).HasColumnName("POST_ID");
                entity.Property(vote => vote.UserId).HasColumnName("USER_ID");
                entity.Property(vote => vote.Value).HasColumnName("VALUE").HasColumnType("tinyint");
            });

            modelBuilder.Entity<PostComments>(entity =>
            {
                entity.ToTable("POST_COMMENTS");
                entity.HasKey(comment => comment.CommentId);
                entity.Property(comment => comment.CommentId).ValueGeneratedOnAdd();
                entity.Property(comment => comment.CommentId).HasColumnName("COMMENT_ID");
                entity.Property(comment => comment.UserId).HasColumnName("USER_ID");
                entity.Property(comment => comment.PostId).HasColumnName("POST_ID");
                entity.Property(comment => comment.CreatedAt).HasColumnName("CREATED_AT");
                entity.Property(comment => comment.UpdatedAt).HasColumnName("UPDATED_AT");
                entity.Property(comment => comment.IsDeleted).HasColumnName("IS_DELETED");
            });

            modelBuilder.Entity<CommentsReply>(entity =>
            {
                entity.ToTable("COMMENTS_REPLY");
                entity.HasKey(reply => reply.ReplyId);
                entity.Property(reply => reply.ReplyId).ValueGeneratedNever();
                entity.Property(reply => reply.ReplyId).HasColumnName("REPLY_ID");
                entity.Property(reply => reply.CommentId).HasColumnName("COMMENT_ID");
            });

            modelBuilder.Entity<CommentVote>(entity =>
            {
                entity.ToTable("COMMENT_VOTES");
                entity.HasKey(vote => new { vote.CommentId, vote.UserId });
                entity.Property(vote => vote.CommentId).HasColumnName("COMMENT_ID");
                entity.Property(vote => vote.UserId).HasColumnName("USER_ID");
                entity.Property(vote => vote.Value).HasColumnName("VALUE").HasColumnType("tinyint");
            });
        }


    }
}
