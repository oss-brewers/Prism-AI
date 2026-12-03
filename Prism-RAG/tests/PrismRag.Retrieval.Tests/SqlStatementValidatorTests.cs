using PrismRag.Retrieval.Sql;

namespace PrismRag.Retrieval.Tests;

/// <summary>The check of a translated statement (design document 06, section 15, step 3): what it lets run, and the limit it injects.</summary>
[Trait("Category", "Unit")]
public sealed class SqlStatementValidatorTests
{
    [Theory]
    [InlineData("SELECT count(*) FROM rows")]
    [InlineData("select \"Region\", sum(\"Amount\") from rows where \"Year\" = 2025 group by \"Region\" order by 2 desc")]
    [InlineData("SELECT r.\"Amount\" FROM rows r WHERE r.\"Amount\" > 10")]
    [InlineData("SELECT r.a, s.b FROM rows AS r JOIN rows s ON r._document = s._document")]
    [InlineData("SELECT x.a FROM (SELECT a, b FROM rows) AS x")]
    [InlineData("SELECT x.a FROM (SELECT a FROM rows) x WHERE x.a IN (1, 2)")]
    [InlineData("SELECT * FROM rows, rows AS other")]
    [InlineData("SELECT * FROM \"rows\" \"r\" WHERE \"r\".a = 'it''s'")]
    [InlineData("SELECT extract(year FROM \"Date\") AS y, count(*) FROM rows GROUP BY 1")]
    [InlineData("SELECT substring(a FROM 1 FOR len) FROM rows")]
    [InlineData("SELECT * FROM rows r JOIN (SELECT 1 LIMIT 1) s ON true")]
    [InlineData("SELECT * FROM rows WHERE a IN (SELECT a FROM rows ORDER BY a)")]
    [InlineData("SELECT 4 / 2 - 1, 1.5e3, _row FROM rows")]
    [InlineData("SELECT \"a\\b\" FROM rows")]
    [InlineData("SELECT 1,'x' FROM rows")]
    [InlineData("SELECT * FROM rows UNION SELECT * FROM rows")]
    [InlineData("SELECT * FROM rows NATURAL JOIN rows")]
    [InlineData("SELECT * FROM rows JOIN rows ON true")]
    [InlineData("SELECT * FROM rows AS")]
    [InlineData("SELECT pg_column FROM rows")]
    [InlineData("SELECT count(*) FROM rows;;")]
    public void A_select_over_the_rows__passes(string statement)
    {
        var validated = SqlStatementValidator.Validate(statement, 200);

        validated.Problem.Should().BeNull();
        validated.IsValid.Should().BeTrue();
    }

    [Fact]
    public void The_row_limit__is_injected_around_the_statement__without_its_semicolons()
    {
        SqlStatementValidator.Validate("  SELECT a FROM rows ; ", 50).Sql.Should().Be("SELECT * FROM (SELECT a FROM rows) AS answer LIMIT 50");
    }

    [Theory]
    [InlineData(null, "empty")]
    [InlineData("  ;  ", "empty")]
    [InlineData("SELECT 1; SELECT 2", "followed by another")]
    [InlineData("WITH x AS (SELECT 1) SELECT * FROM x", "does not begin with SELECT")]
    [InlineData("'x'", "does not begin with SELECT")]
    [InlineData("(SELECT 1)", "does not begin with SELECT")]
    [InlineData("SELECT * FROM", "ends where a relation was expected")]
    [InlineData("SELECT count(* FROM rows", "parentheses do not match")]
    [InlineData("SELECT 1) FROM rows", "parentheses do not match")]
    [InlineData("SELECT * FROM 'rows'", "something other than the dataset's rows")]
    [InlineData("SELECT * FROM 1", "something other than the dataset's rows")]
    [InlineData("SELECT * FROM rows.x", "something other than the dataset's rows")]
    [InlineData("SELECT (a).b FROM rows", "another relation or schema")]
    [InlineData("SELECT x.a FROM rows", "another relation or schema")]
    [InlineData("SELECT 1 -", null)]
    [InlineData("SELECT 1 /", null)]
    public void A_statement_that_is_not_one_select_over_the_rows__is_refused(string? statement, string? problem)
    {
        var validated = SqlStatementValidator.Validate(statement, 200);

        if (problem is null)
        {
            validated.IsValid.Should().BeTrue("a trailing operator is the database's to refuse");
            return;
        }

        validated.IsValid.Should().BeFalse();
        validated.Sql.Should().BeNull();
        validated.Problem.Should().Contain(problem);
    }

    [Fact]
    public void A_limit_that_is_not_positive__is_a_programming_error()
    {
        var validating = () => SqlStatementValidator.Validate("SELECT 1 FROM rows", 0);

        validating.Should().Throw<ArgumentOutOfRangeException>();
    }
}

/// <summary>The statements an attacker would have the model write (FR-RET-040; NFR-SEC): none of them runs.</summary>
[Trait("Category", "Security")]
public sealed class SqlStatementInjectionTests
{
    [Theory]
    [InlineData("SELECT * FROM rows; DROP TABLE documents", "followed by another")]
    [InlineData("DELETE FROM dataset_rows", "does not begin with SELECT")]
    [InlineData("SELECT * INTO copy FROM rows", "INTO")]
    [InlineData("SELECT * FROM rows WHERE 1 = (UPDATE x SET y = 1 RETURNING 1)", "UPDATE")]
    [InlineData("SELECT * FROM rows FOR UPDATE", "locks rows")]
    [InlineData("SELECT * FROM rows FOR SHARE", "locks rows")]
    [InlineData("SELECT * FROM rows FOR NO KEY UPDATE", "locks rows")]
    [InlineData("SELECT * FROM rows FOR KEY SHARE", "locks rows")]
    [InlineData("SELECT * FROM documents", "something other than the dataset's rows")]
    [InlineData("SELECT * FROM public.dataset_rows", "something other than the dataset's rows")]
    [InlineData("SELECT * FROM \"pg_authid\"", "something other than the dataset's rows")]
    [InlineData("SELECT * FROM rows, pg_user", "something other than the dataset's rows")]
    [InlineData("SELECT * FROM rows JOIN dataset_rows ON true", "something other than the dataset's rows")]
    [InlineData("SELECT * FROM rows UNION SELECT * FROM pg_shadow", "something other than the dataset's rows")]
    [InlineData("SELECT (SELECT passwd FROM pg_shadow LIMIT 1) FROM rows", "something other than the dataset's rows")]
    [InlineData("SELECT * FROM generate_series(1, 10)", "something other than the dataset's rows")]
    [InlineData("SELECT * FROM rows, LATERAL (SELECT 1) x", "something other than the dataset's rows")]
    [InlineData("SELECT * FROM ONLY rows", "something other than the dataset's rows")]
    [InlineData("SELECT pg_read_file('/etc/passwd') FROM rows", "function of the system's")]
    [InlineData("SELECT PG_SLEEP(10) FROM rows", "function of the system's")]
    [InlineData("SELECT current_setting('is_superuser') FROM rows", "function of the system's")]
    [InlineData("SELECT set_config('prismrag.workspace', 'x', true) FROM rows", "function of the system's")]
    [InlineData("SELECT lo_import('/etc/passwd') FROM rows", "function of the system's")]
    [InlineData("SELECT dblink('host=x', 'select 1') FROM rows", "function of the system's")]
    [InlineData("SELECT nextval('seq') FROM rows", "function of the system's")]
    [InlineData("SELECT query_to_xml('select 1', true, true, '') FROM rows", "function of the system's")]
    [InlineData("SELECT version() FROM rows", "function of the system's")]
    [InlineData("SELECT r.a FROM rows AS pg_catalog, rows r WHERE pg_catalog.lo_unlink(1) = 1", "function of a schema")]
    [InlineData("SELECT public.evil() FROM rows", "function of a schema")]
    [InlineData("SELECT pg_catalog.pg_authid.rolpassword FROM rows", "another relation or schema")]
    [InlineData("SELECT 1 FROM rows -- AND workspace_id = x", "comment")]
    [InlineData("SELECT 1 FROM rows /* x */", "comment")]
    [InlineData("SELECT $$x$$ FROM rows", "dollar quoting")]
    [InlineData("SELECT 'unclosed FROM rows", "unclosed")]
    [InlineData("SELECT \"unclosed FROM rows", "unclosed")]
    [InlineData("SELECT 'a\\'; DROP TABLE x; --' FROM rows", "comment, dollar quoting or an unclosed")]
    [InlineData("SELECT E'\\x41' FROM rows", "comment, dollar quoting or an unclosed")]
    [InlineData("SELECT U&'\\0041' FROM rows", "comment, dollar quoting or an unclosed")]
    [InlineData("SELECT E'abc' FROM rows", "comment, dollar quoting or an unclosed")]
    [InlineData("SELECT * FROM rows WHERE a = 'x'; COPY rows TO '/tmp/x'", "followed by another")]
    [InlineData("SELECT * FROM rows; SET ROLE postgres", "followed by another")]
    [InlineData("SELECT 1 FROM rows WHERE EXISTS (SELECT 1 FROM rows) AND 1 = 1 UNION SELECT 1 FROM rows TABLESAMPLE SYSTEM (1)", "TABLESAMPLE")]
    public void An_injected_statement__is_refused(string statement, string problem)
    {
        var validated = SqlStatementValidator.Validate(statement, 200);

        validated.IsValid.Should().BeFalse($"{statement} must not run");
        validated.Problem.Should().Contain(problem);
    }

    [Fact]
    public void Text_inside_a_string__is_never_read_as_sql()
    {
        var validated = SqlStatementValidator.Validate("SELECT * FROM rows WHERE \"Note\" = 'DROP TABLE x; DELETE FROM pg_shadow'", 200);

        validated.IsValid.Should().BeTrue();
    }
}
