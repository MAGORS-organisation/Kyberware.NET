package net.kyberware.sdk

import android.app.Application
import android.content.Context
import android.content.SharedPreferences
import net.kyberware.sdk.internal.Clock
import net.kyberware.sdk.internal.SdkLog
import java.io.File
import java.util.Calendar
import java.util.GregorianCalendar
import java.util.Locale
import java.util.TimeZone
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.concurrent.thread

/** The install id used by every literal in `tests/Kyberware.ContractTests/Wire/SdkWireContractTests.cs`. */
internal const val CONTRACT_INSTALL_ID: String = "9f2c1b64-0c3f-4a8e-9c2d-8f4c1f0a77b1"

/** `2026-09-03T10:00:00Z`, the instant used everywhere a timestamp appears in the contract tests. */
internal val CONTRACT_MOMENT_MILLIS: Long = utcMillis(2026, 9, 3, 10, 0, 0)

/** Epoch milliseconds of a UTC wall clock time. */
internal fun utcMillis(year: Int, month: Int, day: Int, hour: Int, minute: Int, second: Int): Long {
    val calendar = GregorianCalendar(TimeZone.getTimeZone("UTC"), Locale.US)
    calendar.clear()
    calendar.set(year, month - 1, day, hour, minute, second)
    calendar.set(Calendar.MILLISECOND, 0)
    return calendar.timeInMillis
}

/** A log that discards everything. */
internal fun silentLog(): SdkLog = SdkLog(KyberwareLogLevel.OFF, KyberwareLogger { _, _, _ -> })

/** A log that records every line, for assertions about what is (not) logged. */
internal class RecordingLogger : KyberwareLogger {
    val lines = ArrayList<String>()

    override fun log(level: KyberwareLogLevel, message: String, throwable: Throwable?) {
        lines += "$level $message"
    }
}

/**
 * A logger as an application can write it: for each line, it calls the SDK on a different thread and waits for the end of
 * this call.
 */
internal class CallingLogger(private val call: () -> Unit) : KyberwareLogger {
    val lines = CopyOnWriteArrayList<String>()

    /** The lines at which the call did not end, because the SDK held a lock. */
    val stuck = CopyOnWriteArrayList<String>()

    /** `true` while a call runs. The lines of the call itself start no further one. */
    private val isCalling = AtomicBoolean()

    override fun log(level: KyberwareLogLevel, message: String, throwable: Throwable?) {
        lines += message
        if (!isCalling.compareAndSet(false, true)) return
        val other = thread(isDaemon = true) { call() }
        other.join(3_000L)
        if (other.isAlive) stuck += message
        isCalling.set(false)
    }
}

/** A clock the test moves by hand. */
internal class ManualClock(var now: Long) : Clock {
    override fun nowMillis(): Long = now
}

/**
 * In-memory [SharedPreferences] so the stores can be tested on the JVM. Only the members the SDK
 * uses are meaningful; the rest satisfy the interface.
 *
 * @param stored what the file has when it is opened.
 * @param write writes the file and returns whether it worked. As in Android, a commit changes the values
 * in memory also when this fails.
 */
internal class FakeSharedPreferences(
    stored: Map<String, Any?> = emptyMap(),
    private val write: (Map<String, Any?>) -> Boolean = { true },
) : SharedPreferences {
    private val values = HashMap(stored)

    /** `true` while the file does not have the values of the last `apply()`. */
    private var isWaiting = false

    /** As in Android, the file gets the values of `apply()` a moment later, and nobody hears of a failure. */
    fun writeWhatWaits() {
        if (isWaiting) write(HashMap(values))
        isWaiting = false
    }

    override fun getAll(): MutableMap<String, *> = HashMap(values)

    override fun getString(key: String, defValue: String?): String? = values[key] as? String ?: defValue

    @Suppress("UNCHECKED_CAST")
    override fun getStringSet(key: String, defValues: MutableSet<String>?): MutableSet<String>? =
        values[key] as? MutableSet<String> ?: defValues

    override fun getInt(key: String, defValue: Int): Int = values[key] as? Int ?: defValue

    override fun getLong(key: String, defValue: Long): Long = values[key] as? Long ?: defValue

    override fun getFloat(key: String, defValue: Float): Float = values[key] as? Float ?: defValue

    override fun getBoolean(key: String, defValue: Boolean): Boolean = values[key] as? Boolean ?: defValue

    override fun contains(key: String): Boolean = values.containsKey(key)

    override fun edit(): SharedPreferences.Editor = Editor()

    override fun registerOnSharedPreferenceChangeListener(listener: SharedPreferences.OnSharedPreferenceChangeListener?) = Unit

    override fun unregisterOnSharedPreferenceChangeListener(listener: SharedPreferences.OnSharedPreferenceChangeListener?) = Unit

    private inner class Editor : SharedPreferences.Editor {
        private val pending = LinkedHashMap<String, Any?>()
        private var clearFirst = false

        override fun putString(key: String, value: String?): SharedPreferences.Editor = apply { pending[key] = value }

        override fun putStringSet(key: String, values: MutableSet<String>?): SharedPreferences.Editor =
            apply { pending[key] = values?.toMutableSet() }

        override fun putInt(key: String, value: Int): SharedPreferences.Editor = apply { pending[key] = value }

        override fun putLong(key: String, value: Long): SharedPreferences.Editor = apply { pending[key] = value }

        override fun putFloat(key: String, value: Float): SharedPreferences.Editor = apply { pending[key] = value }

        override fun putBoolean(key: String, value: Boolean): SharedPreferences.Editor = apply { pending[key] = value }

        override fun remove(key: String): SharedPreferences.Editor = apply { pending[key] = REMOVE }

        override fun clear(): SharedPreferences.Editor = apply { clearFirst = true }

        override fun apply() {
            changeMemory()
            isWaiting = true
        }

        override fun commit(): Boolean {
            changeMemory()
            isWaiting = false
            return write(HashMap(values))
        }

        private fun changeMemory() {
            if (clearFirst) values.clear()
            for ((key, value) in pending) {
                if (value === REMOVE || value == null) values.remove(key) else values[key] = value
            }
            pending.clear()
            clearFirst = false
        }
    }

    private companion object {
        val REMOVE = Any()
    }
}

/**
 * The part of an application that the SDK uses, without a device. The preferences behave as in
 * Android: an object that is open keeps its values in memory, also after the file was deleted, and its
 * next commit writes all of them.
 */
internal class FakeApp(private val files: File) : Application() {
    private val disk = HashMap<String, Map<String, Any?>>()
    private val open = HashMap<String, FakeSharedPreferences>()

    /** All preferences of this process. A deleted file is not open anymore, but a write of it can still wait. */
    private val used = ArrayList<FakeSharedPreferences>()

    /** Who watches the activities. */
    val watchers = ArrayList<ActivityLifecycleCallbacks>()

    /** `true` when no file can be written. Files can still be deleted. */
    var isDiskFull = false

    /** How many writes there are until the process ends. What comes after them never reaches a file. */
    var writesLeft = Int.MAX_VALUE

    /** Runs before each write of preferences, on the thread that writes. */
    @Volatile
    var beforeWrite: () -> Unit = {}

    /** Runs before each deletion of preferences. */
    var beforeDelete: () -> Unit = {}

    /** `false` when the preferences cannot be deleted. */
    var canDelete = true

    override fun getApplicationContext(): Context = this

    override fun registerActivityLifecycleCallbacks(callback: ActivityLifecycleCallbacks) {
        watchers += callback
    }

    override fun unregisterActivityLifecycleCallbacks(callback: ActivityLifecycleCallbacks) {
        watchers -= callback
    }

    override fun getSharedPreferences(name: String, mode: Int): SharedPreferences = open.getOrPut(name) {
        FakeSharedPreferences(disk[name].orEmpty()) { values ->
            beforeWrite()
            if (!isDiskFull && writesLeft-- > 0) disk[name] = values
            !isDiskFull
        }.also { used += it }
    }

    override fun deleteSharedPreferences(name: String): Boolean {
        beforeDelete()
        if (!canDelete) return false
        open.remove(name)
        disk.remove(name)
        return true
    }

    override fun getNoBackupFilesDir(): File = files

    /** The process ends. Only the files stay. */
    fun endProcess() {
        used.forEach { it.writeWhatWaits() }
        used.clear()
        open.clear()
    }

    /** The file as the next process finds it. */
    fun onDisk(name: String): SharedPreferences = FakeSharedPreferences(disk[name].orEmpty())

    /** Everything that is left on the device a moment later: each stored value, and each file. */
    fun leftovers(): List<String> {
        used.forEach { it.writeWhatWaits() }
        return disk.values.flatMap { it.keys } + files.walk().filter { it != files }.map { it.name }
    }
}
