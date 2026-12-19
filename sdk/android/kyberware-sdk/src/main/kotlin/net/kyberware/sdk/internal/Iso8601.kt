package net.kyberware.sdk.internal

import java.util.Calendar
import java.util.GregorianCalendar
import java.util.Locale
import java.util.TimeZone

/**
 * Formats instants the way the engine serialises `DateTimeOffset`: ISO 8601 in UTC with an
 * explicit `+00:00` offset, for example `2026-09-03T10:00:00+00:00`. Milliseconds appear only when
 * they are non-zero, so the whole second case is byte identical to the contract literal in
 * `tests/Kyberware.ContractTests/Wire/SdkWireContractTests.cs`.
 *
 * `java.time` would be the natural tool, but on minSdk 23 it needs core library desugaring in
 * every consuming application, which is a dependency in all but name.
 */
internal object Iso8601 {
    private val utc: TimeZone = TimeZone.getTimeZone("UTC")

    fun format(epochMillis: Long): String {
        val calendar = GregorianCalendar(utc, Locale.US)
        calendar.timeInMillis = epochMillis
        val base = String.format(
            Locale.US,
            "%04d-%02d-%02dT%02d:%02d:%02d",
            calendar.get(Calendar.YEAR),
            calendar.get(Calendar.MONTH) + 1,
            calendar.get(Calendar.DAY_OF_MONTH),
            calendar.get(Calendar.HOUR_OF_DAY),
            calendar.get(Calendar.MINUTE),
            calendar.get(Calendar.SECOND),
        )
        val millis = calendar.get(Calendar.MILLISECOND)
        return if (millis == 0) "$base+00:00" else String.format(Locale.US, "%s.%03d+00:00", base, millis)
    }

    private val pattern = Regex("""^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(?:\.(\d{1,3}))?(?:Z|\+00:00)$""")

    /** Parses the UTC ISO 8601 strings emitted by [format]; returns `null` otherwise. */
    fun parseOrNull(value: String): Long? {
        val match = pattern.matchEntire(value.trim()) ?: return null
        val (year, month, day, hour, minute, second) = match.destructured
        val millisText = match.groupValues[7].padEnd(3, '0')
        return try {
            val calendar = GregorianCalendar(utc, Locale.US)
            calendar.isLenient = false
            calendar.set(
                year.toInt(),
                month.toInt() - 1,
                day.toInt(),
                hour.toInt(),
                minute.toInt(),
                second.toInt(),
            )
            calendar.set(Calendar.MILLISECOND, millisText.toInt())
            calendar.timeInMillis
        } catch (_: IllegalArgumentException) {
            null
        }
    }
}
