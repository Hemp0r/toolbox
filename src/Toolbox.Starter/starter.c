// Sperrt mit Landlock einen Prozess ein und startet darin das Modul. Die Sperre gilt für alles, was das Modul startet, und
// lässt sich nicht mehr lockern. In C, weil .NET nach dem Start viele Threads hat und Landlock nur den eigenen einsperrt.
//
//   module-starter --check
//       Probiert aus, was dieser Kernel wirklich abweist: {"files":true,"network":true,"signals":true}
//   module-starter [--unprotected] [--network] --package <Ordner> --write <Ordner>... -- <Programm> <Argumente>...
//
// Im Zweifel startet nichts: Scheitert eine Regel, endet er mit 126.
//
// Das Modul läuft in einem Kindprozess. Der Starter bleibt draußen, wartet auf dessen Ende und beendet dann alles, was es
// gestartet und zurückgelassen hat.
#define _GNU_SOURCE
#include <arpa/inet.h>
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <stdarg.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/prctl.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/syscall.h>
#include <sys/wait.h>
#include <unistd.h>

// Selbst beschrieben, damit es nicht davon abhängt, wie neu die Kopfdateien beim Bauen sind. Teil der Schnittstelle des
// Kernels, sie ändert sich nicht mehr. Nummern der Aufrufe sind auf allen Architekturen gleich.
#define NR_CREATE_RULESET 444
#define NR_ADD_RULE 445
#define NR_RESTRICT_SELF 446
#define CREATE_VERSION 1u
#define RULE_PATH 1

struct ruleset { uint64_t fs, net, scoped; };
struct path_rule { uint64_t allowed; int32_t parent; } __attribute__((packed));

#define FS_EXECUTE (1ull << 0)
#define FS_WRITE_FILE (1ull << 1)
#define FS_READ_FILE (1ull << 2)
#define FS_READ_DIR (1ull << 3)
#define FS_REMOVE_DIR (1ull << 4)
#define FS_REMOVE_FILE (1ull << 5)
#define FS_MAKE_DIR (1ull << 7)
#define FS_MAKE_REG (1ull << 8)
#define FS_MAKE_SOCK (1ull << 9)
#define FS_REFER (1ull << 13)
#define FS_TRUNCATE (1ull << 14)
#define FS_IOCTL_DEV (1ull << 15)
#define NET_BIND_TCP (1ull << 0)
#define NET_CONNECT_TCP (1ull << 1)
#define SCOPE_ABSTRACT_SOCKET (1ull << 0)
#define SCOPE_SIGNAL (1ull << 1)

#define FS_READ (FS_READ_FILE | FS_READ_DIR)
// Alles, was es auch für einzelne Dateien gibt; mehr weist der Kernel dort ab.
#define FS_FILE (FS_EXECUTE | FS_WRITE_FILE | FS_READ_FILE | FS_TRUNCATE | FS_IOCTL_DEV)
// Bewusst ohne Ausführen, Verknüpfungen, Pipes und Gerätedateien: Darüber ließe sich der Kern täuschen.
#define FS_WRITE (FS_READ | FS_WRITE_FILE | FS_TRUNCATE | FS_REMOVE_DIR | FS_REMOVE_FILE | FS_MAKE_DIR | FS_MAKE_REG \
    | FS_MAKE_SOCK | FS_REFER)

// Erst ab Fassung 3 ist auch das Leeren fremder Dateien gesperrt, vorher ist es kein Schutz.
#define ABI_FILES 3
#define ABI_NETWORK 4
#define ABI_SIGNALS 6

#define MAX_WRITE 8

static _Noreturn void fail(const char *format, ...) {
    int error = errno;
    va_list arguments;
    va_start(arguments, format);
    fputs("module-starter: ", stderr);
    vfprintf(stderr, format, arguments);
    va_end(arguments);
    fprintf(stderr, error ? ": %s\n" : "\n", strerror(error));
    exit(126);
}

// 0: Der Kernel kann es nicht, es ist abgeschaltet oder der Container lässt es nicht zu.
static int landlock_abi(void) {
    long abi = syscall(NR_CREATE_RULESET, NULL, 0, CREATE_VERSION);
    return abi < 0 ? 0 : (int)abi;
}

static uint64_t known_fs(int abi) {
    int bits = abi >= 5 ? 16 : abi >= 3 ? 15 : abi == 2 ? 14 : 13;
    return (1ull << bits) - 1;
}

static void allow(int rules, uint64_t known, const char *path, uint64_t access, int flags) {
    struct stat info;
    struct path_rule rule = {.parent = open(path, O_PATH | O_CLOEXEC | flags)};
    if (rule.parent < 0 || fstat(rule.parent, &info) != 0)
        fail("%s", path);
    if (S_ISLNK(info.st_mode)) {
        errno = ELOOP;
        fail("%s", path);
    }
    rule.allowed = access & known & (S_ISDIR(info.st_mode) ? ~0ull : FS_FILE);
    if (syscall(NR_ADD_RULE, rules, RULE_PATH, &rule, 0) != 0)
        fail("Regel für %s", path);
    close(rule.parent);
}

static int create_rules(int abi, bool network) {
    struct ruleset set = {
        .fs = known_fs(abi),
        .net = abi >= ABI_NETWORK ? NET_BIND_TCP | (network ? 0 : NET_CONNECT_TCP) : 0,
        .scoped = abi >= ABI_SIGNALS ? SCOPE_ABSTRACT_SOCKET | SCOPE_SIGNAL : 0,
    };
    // Ältere Kernel nehmen die längere Struktur an, solange die ihnen unbekannten Felder 0 sind.
    int rules = (int)syscall(NR_CREATE_RULESET, &set, sizeof set, 0);
    if (rules < 0)
        fail("Regeln anlegen");
    return rules;
}

static void restrict_self(int rules) {
    if (syscall(NR_RESTRICT_SELF, rules, 0) != 0)
        fail("Regeln anwenden");
    close(rules);
}

static void no_new_privileges(void) {
    if (prctl(PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0) != 0)
        fail("no_new_privs");
}

// ---- --check

static int connect_error(void) {
    struct sockaddr_in address = {.sin_family = AF_INET, .sin_port = htons(1), .sin_addr.s_addr = htonl(INADDR_LOOPBACK)};
    int fd = socket(AF_INET, SOCK_STREAM | SOCK_CLOEXEC, 0);
    int error = fd < 0 ? 0 : connect(fd, (struct sockaddr *)&address, sizeof address) == 0 ? 0 : errno;
    close(fd);
    return error;
}

static int bind_error(void) {
    struct sockaddr_in address = {.sin_family = AF_INET, .sin_addr.s_addr = htonl(INADDR_LOOPBACK)};
    int fd = socket(AF_INET, SOCK_STREAM | SOCK_CLOEXEC, 0);
    int error = fd < 0 ? 0 : bind(fd, (struct sockaddr *)&address, sizeof address) == 0 ? 0 : errno;
    close(fd);
    return error;
}

static int open_error(const char *path) {
    int fd = open(path, O_RDONLY | O_CLOEXEC);
    int error = fd < 0 ? errno : 0;
    close(fd);
    return error;
}

// Jeder Versuch muss vorher gelingen und danach scheitern, sonst bewiese er nichts.
static int try_out(int abi) {
    int result = 0;
    bool readable = open_error("/etc/passwd") == 0;
    bool connects = connect_error() != EACCES, binds = bind_error() == 0;
    bool signals = kill(getppid(), 0) == 0;
    no_new_privileges();
    restrict_self(create_rules(abi, false));
    if (abi >= ABI_FILES && readable && open_error("/etc/passwd") == EACCES)
        result |= 1;
    if (connects && binds && connect_error() == EACCES && bind_error() == EACCES)
        result |= 2;
    if (signals && kill(getppid(), 0) != 0 && errno == EPERM)
        result |= 4;
    return result;
}

static int check(void) {
    int abi = landlock_abi(), status, result = 0;
    if (abi > 0) {
        pid_t child = fork();
        if (child == 0)
            _exit(try_out(abi));
        if (child < 0 || waitpid(child, &status, 0) != child)
            fail("Ausprobieren");
        // Mit 126 ist eine Regel gescheitert, also ist auf keine Verlass.
        if (WIFEXITED(status) && WEXITSTATUS(status) != 126)
            result = WEXITSTATUS(status);
    }
#define YES(bit) (result & (bit) ? "true" : "false")
    printf("{\"files\":%s,\"network\":%s,\"signals\":%s}\n", YES(1), YES(2), YES(4));
    return 0;
}

// ---- Start

static void prefer_as_victim(void) {
    // Wird der Speicher knapp, trifft es das Modul vor dem Kern, aber nach den schweren Aufgaben mit 1000.
    int fd = open("/proc/self/oom_score_adj", O_WRONLY | O_CLOEXEC);
    if (fd < 0 || write(fd, "500", 3) != 3)
        fputs("module-starter: oom_score_adj ließ sich nicht setzen\n", stderr);
    close(fd);
}

// Ob der Prozess ein direktes Kind des Starters ist.
static bool is_child(int pid) {
    char path[64], text[512];
    snprintf(path, sizeof path, "/proc/%d/stat", pid);
    int fd = open(path, O_RDONLY | O_CLOEXEC);
    ssize_t length = fd < 0 ? -1 : read(fd, text, sizeof text - 1);
    close(fd);
    if (length <= 0)
        return false;
    text[length] = 0;
    // Der Name des Programms steht in Klammern und kann selbst welche enthalten.
    const char *rest = strrchr(text, ')');
    char state;
    int parent;
    return rest != NULL && sscanf(rest + 1, " %c %d", &state, &parent) == 2 && parent == (int)getpid();
}

static void kill_children(void) {
    DIR *all = opendir("/proc");
    if (all == NULL)
        return;
    for (struct dirent *entry; (entry = readdir(all)) != NULL;) {
        int pid = atoi(entry->d_name);
        // Eine Nummer wird erst wieder vergeben, wenn der Starter das Kind abgeholt hat, also trifft es kein anderes.
        if (pid > 0 && is_child(pid))
            kill(pid, SIGKILL);
    }
    closedir(all);
}

// Bleibt außerhalb der Sperre, damit das Modul ihn nicht beenden kann.
static int supervise(pid_t module) {
    int status, result = 126;
    // Sonst bliebe die Ausgabe offen, wenn das Modul sie schließt.
    if (syscall(SYS_close_range, 0u, ~0u, 0u) != 0)
        for (int fd = 0; fd < 3; fd++)
            close(fd);
    for (;;) {
        pid_t ended = waitpid(-1, &status, 0);
        if (ended < 0 && errno != EINTR)
            break;
        if (ended == module) {
            result = WIFEXITED(status) ? WEXITSTATUS(status) : 128 + WTERMSIG(status);
            break;
        }
    }
    // Die Enkel fallen nach und nach an den Starter, deshalb so lange, bis keines mehr da ist.
    for (;;) {
        kill_children();
        pid_t ended;
        while ((ended = waitpid(-1, NULL, WNOHANG)) > 0) {
        }
        if (ended < 0 && errno == ECHILD)
            return result;
        usleep(2000);
    }
}

int main(int count, char **arguments) {
    if (count == 2 && strcmp(arguments[1], "--check") == 0)
        return check();

    bool unprotected = false, network = false;
    const char *package = NULL, *write_to[MAX_WRITE];
    int writes = 0, i = 1;
    errno = 0;
    for (; i < count && strcmp(arguments[i], "--") != 0; i++) {
        const char *name = arguments[i];
        if (strcmp(name, "--unprotected") == 0)
            unprotected = true;
        else if (strcmp(name, "--network") == 0)
            network = true;
        else if (strcmp(name, "--package") == 0 && package == NULL && i + 1 < count)
            package = arguments[++i];
        else if (strcmp(name, "--write") == 0 && writes < MAX_WRITE && i + 1 < count)
            write_to[writes++] = arguments[++i];
        else
            fail("unerwartet: %s", name);
    }
    char **program = arguments + i + 1;
    if (i + 1 >= count || package == NULL)
        fail("--package und ein Programm fehlen");

    // Nichts vom Kern mitnehmen, etwa eine offene Datenbank: Landlock prüft nur das Öffnen.
    if (syscall(SYS_close_range, 3u, ~0u, 0u) != 0 && errno != ENOSYS)
        fail("Dateien schließen");
    no_new_privileges();

    int abi = landlock_abi();
    if (abi < ABI_FILES && !unprotected) {
        errno = 0;
        fail("Dieser Server kann Module nicht abschotten.");
    }

    // Verwaiste Enkel kommen damit zum Starter statt zum Kern, auch aus einer eigenen Sitzung.
    if (prctl(PR_SET_CHILD_SUBREAPER, 1, 0, 0, 0) != 0)
        fail("PR_SET_CHILD_SUBREAPER");
    pid_t starter = getpid(), module = fork();
    if (module < 0)
        fail("fork");
    if (module > 0)
        return supervise(module);
    // Endet der Starter, endet auch das Modul.
    if (prctl(PR_SET_PDEATHSIG, SIGKILL, 0, 0, 0) != 0 || getppid() != starter)
        fail("PR_SET_PDEATHSIG");

    prefer_as_victim();
    if (abi > 0) {
        uint64_t known = known_fs(abi);
        int rules = create_rules(abi, network);
        allow(rules, known, "/usr", FS_READ | FS_EXECUTE, 0);
        allow(rules, known, package, FS_READ | FS_EXECUTE, O_NOFOLLOW);
        allow(rules, known, "/etc", FS_READ, 0);
        allow(rules, known, "/proc", FS_READ, 0);
        allow(rules, known, "/dev/urandom", FS_READ, 0);
        allow(rules, known, "/dev/null", FS_READ | FS_WRITE_FILE, 0);
        for (int w = 0; w < writes; w++)
            allow(rules, known, write_to[w], FS_WRITE, O_NOFOLLOW);
        restrict_self(rules);
    }

    execv(program[0], program);
    fail("%s", program[0]);
}
