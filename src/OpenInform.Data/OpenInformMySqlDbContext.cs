using Microsoft.EntityFrameworkCore;

namespace OpenInform.Data;

public class OpenInformMySqlDbContext(DbContextOptions<OpenInformMySqlDbContext> options)
    : OpenInformDbContext(options);
