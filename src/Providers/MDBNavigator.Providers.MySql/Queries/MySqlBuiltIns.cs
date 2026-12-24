using System.Collections.Frozen;

namespace MDBNavigator.Providers.MySql
{
    // Words that may stand before a bracket in a statement that is stopped at the row limit (MySqlStatementRules.MayBeStopped).
    // A word that is missing only costs time: the statement is then read to its end. One too many could let a function's writes be
    // undone without a word, so MySqlRunnerTests tries each of them on both servers. Don't add one without that test, and not
    // JSON_TABLE (on MariaDB it can be a stored function), ANY, SOME, GET_LOCK or SLEEP.
    // One thing has no bracket and so isn't seen: MariaDB's NEXT VALUE FOR s. That is harmless, because a sequence never takes a
    // number back: a stopped statement only uses fewer.
    internal static class MySqlBuiltIns
    {
        // No function can have one of these names without quotes, so a bracket after one (blanks may come between) is never a
        // call of the database's own.
        internal static readonly FrozenSet<string> Reserved = Words(
            "ALL AND AS BETWEEN BINARY BY CASE CHAR CONVERT CURRENT_DATE CURRENT_TIME CURRENT_TIMESTAMP CURRENT_USER DECIMAL "
            + "DISTINCT DIV ELSE EXCEPT EXISTS FORCE FROM HAVING IF IN INDEX INSERT INTERSECT INTERVAL JOIN KEY LEFT LIKE LIMIT "
            + "LOCALTIME LOCALTIMESTAMP MATCH MOD NOT ON OR OVER PARTITION REGEXP REPEAT REPLACE RIGHT RLIKE SELECT STRAIGHT_JOIN "
            + "THEN UNION USING UTC_DATE UTC_TIME UTC_TIMESTAMP VALUES VARBINARY VARCHAR WHEN WHERE XOR");

        // The server's own functions when the bracket follows directly. With a blank before it, the server may take a stored
        // function of that name instead (count (id)), which can write.
        internal static readonly FrozenSet<string> Functions = Words(
            "ABS ACOS ADDDATE ADDTIME AES_DECRYPT AES_ENCRYPT ASCII ASIN ATAN ATAN2 AVG BIN BIT_AND BIT_COUNT BIT_LENGTH BIT_OR "
            + "BIT_XOR CAST CEIL CEILING CHARACTER_LENGTH CHARSET CHAR_LENGTH COALESCE COLLATION COMPRESS CONCAT CONCAT_WS "
            + "CONNECTION_ID CONV CONVERT_TZ COS COT COUNT CRC32 CUME_DIST CURDATE CURTIME DATABASE DATE DATEDIFF DATE_ADD "
            + "DATE_FORMAT DATE_SUB DAY DAYNAME DAYOFMONTH DAYOFWEEK DAYOFYEAR DEGREES DENSE_RANK ELT EXP EXPORT_SET EXTRACT "
            + "EXTRACTVALUE FIELD FIND_IN_SET FIRST_VALUE FLOOR FORMAT FROM_BASE64 FROM_DAYS FROM_UNIXTIME GREATEST GROUP_CONCAT HEX "
            + "HOUR IFNULL INET6_ATON INET6_NTOA INET_ATON INET_NTOA INSTR ISNULL JSON_ARRAY JSON_ARRAYAGG JSON_ARRAY_APPEND "
            + "JSON_ARRAY_INSERT JSON_CONTAINS JSON_CONTAINS_PATH JSON_DEPTH JSON_EXTRACT JSON_INSERT JSON_KEYS JSON_LENGTH "
            + "JSON_MERGE_PATCH JSON_MERGE_PRESERVE JSON_OBJECT JSON_OBJECTAGG JSON_QUOTE JSON_REMOVE JSON_REPLACE JSON_SEARCH "
            + "JSON_SET JSON_TYPE JSON_UNQUOTE JSON_VALID JSON_VALUE LAG LAST_DAY LAST_VALUE LCASE LEAD LEAST LENGTH LN LOCATE LOG "
            + "LOG10 LOG2 LOWER LPAD LTRIM MAKEDATE MAKETIME MAX MD5 MICROSECOND MID MIN MINUTE MONTH MONTHNAME NOW NTH_VALUE NTILE "
            + "NULLIF OCT OCTET_LENGTH ORD PERCENT_RANK PERIOD_ADD PERIOD_DIFF PI POSITION POW POWER QUARTER QUOTE RADIANS RAND RANK "
            + "REGEXP_INSTR REGEXP_REPLACE REGEXP_SUBSTR REVERSE ROUND ROW ROW_NUMBER RPAD RTRIM SCHEMA SECOND SEC_TO_TIME SHA SHA1 "
            + "SHA2 SIGN SIN SOUNDEX SPACE SQRT STD STDDEV STDDEV_POP STDDEV_SAMP STRCMP STR_TO_DATE ST_ASGEOJSON ST_ASTEXT ST_ASWKT "
            + "ST_CONTAINS ST_DISTANCE ST_GEOMFROMTEXT ST_INTERSECTS ST_SRID ST_WITHIN ST_X ST_Y SUBDATE SUBSTR SUBSTRING "
            + "SUBSTRING_INDEX SUBTIME SUM SYSDATE TAN TIME TIMEDIFF TIMESTAMP TIMESTAMPADD TIMESTAMPDIFF TIME_FORMAT TIME_TO_SEC "
            + "TO_BASE64 TO_DAYS TO_SECONDS TRIM TRUNCATE UCASE UNCOMPRESS UNHEX UNIX_TIMESTAMP UPDATEXML UPPER USER UUID VARIANCE "
            + "VAR_POP VAR_SAMP VERSION WEEK WEEKDAY WEEKOFYEAR YEAR YEARWEEK");

        // directly: nothing at all stands between the word and the bracket.
        public static bool MayPrecedeBracket(string word, bool directly) => Reserved.Contains(word) || (directly && Functions.Contains(word));

        private static FrozenSet<string> Words(string text) => text.Split(' ').ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }
}
