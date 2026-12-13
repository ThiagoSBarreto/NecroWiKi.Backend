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
                entity.Property(account => account.Password).HasColumnName("PASSWORD_HASH").HasMaxLength(255).IsRequired();
                entity.Property(account => account.Role).HasColumnName("ROLE").HasMaxLength(16).IsRequired();
            });

            modelBuilder.Entity<SaveStateUser>(entity =>
            {
                entity.ToTable("SAVE_STATE_USERS");
                entity.HasKey(user => user.Id);
                entity.Property(user => user.Id).HasColumnName("ID").HasColumnType("int(11)");
                entity.Property(user => user.UserId).HasColumnName("UserId").HasColumnType("int(11)");
                entity.HasOne(user => user.Account).WithMany().HasForeignKey(user => user.UserId);
            });

            modelBuilder.Entity<Post>(entity =>
            {
                entity.ToTable("POSTS");
                entity.HasKey(post => post.Id);
                entity.Property(post => post.Id).HasColumnName("ID");
                entity.Property(post => post.UserId).HasColumnName("USER_ID");
                entity.Property(post => post.CreatedAt).HasColumnName("CREATED_AT");
                entity.Property(post => post.UpdatedAt).HasColumnName("UPDATED_AT");
            });
        }


    }
}
