using Microsoft.EntityFrameworkCore;

namespace OpenInform.Data;

// One context type per provider so each carries its own migration set
// (EF Core's multiple-context-types pattern for multiple providers).
public class OpenInformSqliteDbContext(DbContextOptions<OpenInformSqliteDbContext> options)
    : OpenInformDbContext(options);
