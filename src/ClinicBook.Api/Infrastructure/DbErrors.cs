using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace ClinicBook.Api.Infrastructure;

internal static class DbErrors
{
    // MySQL error 1062 (ER_DUP_ENTRY): a unique index or primary key rejected the row.
    private const int DuplicateEntry = 1062;

    public static bool IsUniqueViolation(this DbUpdateException exception) =>
        exception.InnerException is MySqlException { Number: DuplicateEntry };
}
