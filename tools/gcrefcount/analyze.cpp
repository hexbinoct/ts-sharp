// What reference counting would free, from the file of a census (src/TsSharp.Gc/census.h). See docs/GC-REFCOUNT.md.
//
//   analyze DUMP NAMES [--until POINT] [--weak FIELD,FIELD,...]... [--greedy N] [--rows N] [--region] [--exit] [--objects]
//
// NAMES is the output of names.py. --until: look at what was dead at this point; the last one but one if not given, since at the last
// one the program has ended. --weak: what if these fields were not counted (Ast_Node.Parent; "Ast_Symbol." is all of a type)? Can be repeated.
// --region: who refers to what was allocated since the last end of a project, at the point where the file was written.
// --exit: look at the last point.
#include "../../src/TsSharp.Gc/census.h"
#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fcntl.h>
#include <map>
#include <set>
#include <string>
#include <sys/mman.h>
#include <sys/stat.h>
#include <unordered_map>
#include <vector>
using std::string, std::vector;

static constexpr double MB = 1 << 20;
static const char* const Phases[] = {"other", "parse", "bind", "check", "emit", "server"};
static const char* const Kinds[] = {"", "loaded", "project ended", "process ended"};

struct Member { string name, type; uint32_t offset; };
struct Type { uint32_t size = 0; string base; vector<Member> members; };

struct Sum {
    uint64_t objects = 0, bytes = 0;
    void add(uint32_t size8) { objects++, bytes += size8 * 8ull; }
};
static double percent(double part, double whole) { return whole ? 100 * part / whole : 0; }

struct Dump {
    CensusHeader header;
    const CensusObject* objects;
    const CensusReference* references;
    const CensusPoint* points;
    const CensusType* types;
    vector<uint64_t> first; // of the references of each object
    vector<string> names;
    std::unordered_map<string, Type> layout;
    std::unordered_map<uint64_t, uint32_t> fieldOf; // type and offset -> number of the field
    vector<string> fields;
    std::map<string, uint32_t> fieldNumbers;
    vector<uint16_t> field; // of each reference

    Dump(const char* path, const char* namesPath) {
        int file = open(path, O_RDONLY);
        struct stat info;
        if (file < 0 || fstat(file, &info)) perror(path), exit(1);
        auto data = (const char*)mmap(nullptr, info.st_size, PROT_READ, MAP_PRIVATE, file, 0);
        memcpy(&header, data, sizeof header);
        if (memcmp(header.magic, "TSGCREF1", 8)) fprintf(stderr, "%s: not a census\n", path), exit(1);
        objects = (const CensusObject*)(data + sizeof header);
        references = (const CensusReference*)(objects + header.objects);
        points = (const CensusPoint*)(references + header.references);
        types = (const CensusType*)(points + header.points);
        first.resize(header.objects + 1);
        for (uint64_t i = 0; i < header.objects; i++) first[i + 1] = first[i] + objects[i].references;
        readNames(namesPath);
        field.resize(header.references);
        for (uint64_t i = 0; i < header.objects; i++) {
            uint16_t type = objects[i].type;
            bool isArray = types[type].flags & 0x80000000;
            uint32_t each = types[type].flags & 0xFFFF;
            for (uint64_t r = first[i]; r < first[i + 1]; r++) {
                uint32_t offset = references[r].offset;
                if (isArray && each) offset = 16 + (offset - 16) % each;
                auto [at, isNew] = fieldOf.try_emplace((uint64_t)type << 32 | offset, 0);
                if (isNew) at->second = number(nameField(names[type], offset));
                field[r] = (uint16_t)at->second;
            }
        }
    }

    uint32_t number(const string& name) {
        auto [at, isNew] = fieldNumbers.try_emplace(name, (uint32_t)fields.size());
        if (isNew) fields.push_back(name);
        return at->second;
    }

    void readNames(const char* path) {
        std::unordered_map<uint64_t, string> all;
        FILE* file = fopen(path, "r");
        if (!file) perror(path), exit(1);
        static char line[1 << 16], a[1 << 15], b[1 << 15];
        Type* current = nullptr;
        while (fgets(line, sizeof line, file)) {
            unsigned long long n;
            if (sscanf(line, "T %s %llu %s", a, &n, b) == 3) {
                current = &layout[a];
                current->size = (uint32_t)n;
                current->base = b;
            } else if (sscanf(line, "M %s %llu %s", a, &n, b) == 3) {
                current->members.push_back({a, b, (uint32_t)n});
            } else if (sscanf(line, "V %llu %s", &n, a) == 2) {
                all[n] = a;
            }
        }
        fclose(file);
        for (uint64_t i = 0; i < header.types; i++) {
            auto at = all.find(types[i].address);
            names.push_back(at != all.end() ? at->second : "type at " + std::to_string(types[i].address));
        }
    }

    /// The field at an offset, with the class that declares it: "Ast_Node.Parent".
    string nameField(string type, uint32_t offset) const {
        if (type.rfind("__Array<", 0) == 0) {
            string element = type.substr(8, type.size() - 9);
            auto at = layout.find(element);
            // An array of structs, if the element has a layout without a base class.
            if (at != layout.end() && at->second.base == "-" && !at->second.members.empty()) return type + "[]" + nameField(element, offset - 16).substr(element.size());
            return type + "[]";
        }
        string start = type;
        for (int depth = 0; depth < 20; depth++) {
            auto at = layout.find(type);
            if (at == layout.end()) break;
            const Member* best = nullptr;
            for (auto& m : at->second.members)
                if (m.offset <= offset && (!best || m.offset > best->offset)) best = &m;
            if (best && (best->type.back() == '&' ? best->offset == offset : true)) {
                if (best->type.back() == '&') return type + "." + best->name;
                auto inner = layout.find(best->type);
                if (inner != layout.end() && offset - best->offset < inner->second.size)
                    return type + "." + best->name + nameField(best->type, offset - best->offset).substr(best->type.size());
            }
            if (at->second.base == "-" || at->second.base.empty()) break;
            type = at->second.base;
        }
        return start + "." + std::to_string(offset);
    }
};

struct Weak {
    string text;
    vector<uint8_t> is; // per field
    Weak(const Dump& d, const string& list) : text(list), is(d.fields.size()) {
        for (size_t at = 0; at < list.size();) {
            size_t end = std::min(list.find(',', at), list.size());
            string name = list.substr(at, end - at);
            bool found = false;
            for (size_t f = 0; f < d.fields.size(); f++)
                if (d.fields[f] == name || (name.back() == '.' && d.fields[f].rfind(name, 0) == 0) || (name[0] == '*' && d.fields[f].size() >= name.size() && !d.fields[f].compare(d.fields[f].size() - name.size() + 1, string::npos, name, 1)))
                    is[f] = found = true;
            if (!found) fprintf(stderr, "no field %s\n", name.c_str());
            at = end + 1;
        }
    }
};

/// Which objects of a set have been freed when all references from outside of the set are gone.
struct Peel {
    vector<uint32_t> count;
    vector<uint8_t> isFreed;
    Sum freed, all;

    /// group(i): objects with the same number (not 0) die together, and references from other groups do not count.
    template <typename Group> Peel(const Dump& d, const Weak& weak, Group group) : count(d.header.objects), isFreed(d.header.objects) {
        vector<uint32_t> ready;
        auto forEach = [&](uint32_t i, auto visit) {
            int mine = group(d.objects[i]);
            for (uint64_t r = d.first[i]; r < d.first[i + 1]; r++) {
                uint32_t to = d.references[r].to;
                if (!weak.is[d.field[r]] && group(d.objects[to]) == mine) visit(to);
            }
        };
        for (uint32_t i = 0; i < d.header.objects; i++) {
            if (!group(d.objects[i])) continue;
            all.add(d.objects[i].size8);
            forEach(i, [&](uint32_t to) { count[to]++; });
        }
        for (uint32_t i = 0; i < d.header.objects; i++)
            if (group(d.objects[i]) && !count[i]) ready.push_back(i);
        while (!ready.empty()) {
            uint32_t i = ready.back();
            ready.pop_back();
            isFreed[i] = 1;
            freed.add(d.objects[i].size8);
            forEach(i, [&](uint32_t to) { if (!--count[to]) ready.push_back(to); });
        }
    }
};

/// Strongly connected components of the objects that count for nothing else.
struct Components {
    vector<uint32_t> of; // number of the component, 0: not in the set
    vector<Sum> sums;    // of each
    Components(const Dump& d, const Weak& weak, const vector<uint8_t>& in) : of(d.header.objects), sums(1) {
        uint32_t n = (uint32_t)d.header.objects, next = 1;
        vector<uint32_t> index(n), low(n), stack;
        struct Frame { uint32_t node; uint64_t at; };
        vector<Frame> frames;
        for (uint32_t start = 0; start < n; start++) {
            if (!in[start] || index[start]) continue;
            frames.push_back({start, d.first[start]});
            index[start] = low[start] = next++;
            stack.push_back(start);
            while (!frames.empty()) {
                auto& [node, at] = frames.back();
                uint32_t v = node;
                if (at < d.first[v + 1]) {
                    uint64_t r = at++;
                    uint32_t to = d.references[r].to;
                    if (weak.is[d.field[r]] || !in[to] || of[to]) continue;
                    if (!index[to]) {
                        index[to] = low[to] = next++;
                        stack.push_back(to);
                        frames.push_back({to, d.first[to]});
                    } else {
                        low[v] = std::min(low[v], index[to]);
                    }
                    continue;
                }
                frames.pop_back();
                if (!frames.empty()) low[frames.back().node] = std::min(low[frames.back().node], low[v]);
                if (low[v] == index[v]) {
                    Sum sum;
                    uint32_t w;
                    do {
                        w = stack.back();
                        stack.pop_back();
                        of[w] = (uint32_t)sums.size();
                        sum.add(d.objects[w].size8);
                    } while (w != v);
                    sums.push_back(sum);
                }
            }
        }
    }
};

template <typename T> static vector<int> orderBy(const vector<T>& items, uint64_t T::*key) {
    vector<int> order(items.size());
    for (size_t i = 0; i < order.size(); i++) order[i] = (int)i;
    std::sort(order.begin(), order.end(), [&](int a, int b) { return items[a].*key > items[b].*key; });
    return order;
}

/// Everything alive that would be freed too early: only fields that are not counted still lead there.
static Sum tooEarly(const Dump& d, const Weak& weak, vector<Sum>* byType) {
    vector<uint8_t> seen(d.header.objects);
    vector<uint32_t> stack;
    auto visit = [&](uint32_t i) { if (!seen[i]) seen[i] = 1, stack.push_back(i); };
    for (uint32_t i = 0; i < d.header.objects; i++)
        if (d.objects[i].isRoot) visit(i);
    while (!stack.empty()) {
        uint32_t i = stack.back();
        stack.pop_back();
        for (uint64_t r = d.first[i]; r < d.first[i + 1]; r++)
            if (!weak.is[d.field[r]]) visit(d.references[r].to);
    }
    Sum sum;
    for (uint32_t i = 0; i < d.header.objects; i++)
        if (!d.objects[i].death && !seen[i]) {
            sum.add(d.objects[i].size8);
            if (byType) (*byType)[d.objects[i].type].add(d.objects[i].size8);
        }
    return sum;
}

static void region(const Dump& d, int rows) {
    int end = (int)d.header.points - 1, begin = 0; // the project is what was allocated in between
    for (int p = 1; p < end; p++)
        if (d.points[p].kind == CensusProjectEnd) begin = p;
    auto isInside = [&](uint32_t i) { return d.objects[i].birth > begin; };
    Sum inside, escaped;
    vector<Sum> types(d.names.size());
    vector<uint8_t> seen(d.header.objects);
    struct Link { uint64_t references = 0, bytes = 0, objects = 0; };
    std::map<string, Link> links;
    vector<std::pair<uint32_t, string>> entries;
    for (uint32_t i = 0; i < d.header.objects; i++) {
        const CensusObject& o = d.objects[i];
        if (isInside(i)) {
            inside.add(o.size8);
            if (!o.death) escaped.add(o.size8), types[o.type].add(o.size8);
            if (o.isRoot) entries.push_back({i, "(stack, static or handle) -> " + d.names[o.type]});
        } else if (!o.death) {
            for (uint64_t r = d.first[i]; r < d.first[i + 1]; r++) {
                uint32_t to = d.references[r].to;
                if (isInside(to)) entries.push_back({to, d.names[o.type] + ": " + d.fields[d.field[r]] + " -> " + d.names[d.objects[to].type]});
            }
        }
    }
    printf("\n## From point %d to %d (%s): one region?\n\n%.1f MB in %llu objects were allocated. %.1f MB in %llu objects of them are still in use.\n", begin, end,
        Kinds[d.points[end].kind], inside.bytes / MB, (unsigned long long)inside.objects, escaped.bytes / MB, (unsigned long long)escaped.objects);
    // What hangs on each entry, counted for the first one that leads there.
    std::stable_sort(entries.begin(), entries.end(), [](auto& a, auto& b) { return a.second < b.second; });
    for (auto& [start, name] : entries) {
        Link& link = links[name];
        link.references++;
        if (seen[start]) continue;
        vector<uint32_t> stack{start};
        seen[start] = 1;
        while (!stack.empty()) {
            uint32_t i = stack.back();
            stack.pop_back();
            link.objects++, link.bytes += d.objects[i].size8 * 8ull;
            for (uint64_t r = d.first[i]; r < d.first[i + 1]; r++) {
                uint32_t to = d.references[r].to;
                if (isInside(to) && !seen[to]) seen[to] = 1, stack.push_back(to);
            }
        }
    }
    vector<std::pair<string, Link>> sorted(links.begin(), links.end());
    std::sort(sorted.begin(), sorted.end(), [](auto& a, auto& b) { return a.second.bytes > b.second.bytes; });
    printf("\n| Reference from outside | references | objects behind it | MB |\n|---|---:|---:|---:|\n");
    for (size_t i = 0; i < sorted.size() && i < (size_t)rows; i++)
        printf("| `%s` | %llu | %llu | %.2f |\n", sorted[i].first.c_str(), (unsigned long long)sorted[i].second.references, (unsigned long long)sorted[i].second.objects, sorted[i].second.bytes / MB);
    printf("\n%zu kinds of references, %zu in total.\n\n| Still in use | objects | MB |\n|---|---:|---:|\n", sorted.size(), entries.size());
    auto order = orderBy(types, &Sum::bytes);
    for (int i = 0; i < rows && types[order[i]].objects; i++) printf("| `%s` | %llu | %.2f |\n", d.names[order[i]].c_str(), (unsigned long long)types[order[i]].objects, types[order[i]].bytes / MB);
}

int main(int argc, char** argv) {
    if (argc < 3) return fprintf(stderr, "analyze DUMP NAMES ...: see the source\n"), 1;
    setvbuf(stdout, nullptr, _IOLBF, 0);
    Dump d(argv[1], argv[2]);
    int until = (int)d.header.points - 2, rows = 25, greedy = 0;
    bool wantsRegion = false, isExit = false, wantsObjects = false;
    vector<Weak> weak;
    for (int i = 3; i < argc; i++) {
        string arg = argv[i];
        if (arg == "--region") wantsRegion = true;
        else if (arg == "--exit") isExit = true;
        else if (arg == "--objects") wantsObjects = true;
        else if (i + 1 == argc) return 1;
        else if (arg == "--until") until = atoi(argv[++i]);
        else if (arg == "--weak") weak.emplace_back(d, argv[++i]);
        else if (arg == "--greedy") greedy = atoi(argv[++i]);
        else if (arg == "--rows") rows = atoi(argv[++i]);
        else return 1;
    }
    int last = (int)d.header.points - 1;
    if (isExit) until = last;
    Weak none(d, "");
    printf("%llu objects, %llu references, %llu types; looking at point %d of %d\n", (unsigned long long)d.header.objects, (unsigned long long)d.header.references,
        (unsigned long long)d.header.types, until, last);
    if (wantsRegion) {
        region(d, rows);
        return 0;
    }

    if (wantsObjects) { // for sample/check.py: garbage and what is freed of it, in objects
        Peel peel(d, weak.empty() ? none : weak[0], [&](const CensusObject& o) { return o.death && o.death <= until; });
        vector<std::pair<uint64_t, uint64_t>> counts(d.names.size());
        for (uint64_t i = 0; i < d.header.objects; i++)
            if (d.objects[i].death && d.objects[i].death <= until) counts[d.objects[i].type].first++, counts[d.objects[i].type].second += peel.isFreed[i];
        for (size_t t = 0; t < counts.size(); t++) printf("= %s %llu %llu\n", d.names[t].c_str(), (unsigned long long)counts[t].first, (unsigned long long)counts[t].second);
        return 0;
    }

    // ---- Over time. In one program nothing is collected but by counting; in the other a trace at each point removes the cycles.
    vector<Sum> born(last + 1), died(last + 1);
    for (uint64_t i = 0; i < d.header.objects; i++) {
        const CensusObject& o = d.objects[i];
        if (o.birth <= last) born[o.birth].add(o.size8);
        if (o.death) died[o.death].add(o.size8);
    }
    printf("\n## Over time\n\n| Point | allocated MB | alive MB | garbage so far MB | freed by counting MB | |\n|---:|---:|---:|---:|---:|---:|\n");
    int step = std::max(1, last / 12);
    for (int p = 1; p <= last; p++) {
        if (p % step && !d.points[p].kind && p != until) continue;
        Peel peel(d, none, [&](const CensusObject& o) { return o.death && o.death <= p; });
        printf("| %d %s | %.0f | %.1f | %.1f | %.1f | %.1f %% |\n", p, Kinds[d.points[p].kind], d.points[p].allocated / MB, d.points[p].liveBytes / MB, peel.all.bytes / MB,
            peel.freed.bytes / MB, percent(peel.freed.bytes, peel.all.bytes));
    }

    auto isDead = [&](const CensusObject& o) { return o.death && o.death <= until; };
    Peel peel(d, none, isDead);
    {
        Peel each(d, none, [&](const CensusObject& o) { return o.death <= until ? o.death : 0; });
        printf("\nGarbage up to point %d: %.1f MB in %.2f M objects. Counting frees %.1f MB (%.1f %%) in %.2f M objects (%.1f %%); if a trace removes cycles at each point, "
               "%.1f MB (%.1f %%) in %.2f M objects (%.1f %%).\n", until, peel.all.bytes / MB, peel.all.objects / 1e6, peel.freed.bytes / MB, percent(peel.freed.bytes, peel.all.bytes),
            peel.freed.objects / 1e6, percent(peel.freed.objects, peel.all.objects), each.freed.bytes / MB, percent(each.freed.bytes, each.all.bytes), each.freed.objects / 1e6,
            percent(each.freed.objects, each.all.objects));
    }

    // ---- By age
    {
        const int limits[] = {0, 1, 3, 7, 15, 250};
        const double interval = last > 2 ? (d.points[last - 1].allocated - d.points[0].allocated) / MB / (last - 1) : 0;
        Sum all[6], freed[6];
        for (uint64_t i = 0; i < d.header.objects; i++) {
            const CensusObject& o = d.objects[i];
            if (!isDead(o)) continue;
            int row = 0;
            while (o.death - o.birth > limits[row]) row++;
            all[row].add(o.size8);
            if (peel.isFreed[i]) freed[row].add(o.size8);
        }
        printf("\n## By age\n\nAge in points, which are %.0f MB of allocation apart on average.\n\n| Dead at which point after its allocation | garbage MB | objects M | freed by counting MB | | of the objects |\n|---|---:|---:|---:|---:|---:|\n", interval);
        const char* names[] = {"the first", "the second", "3rd or 4th", "5th to 8th", "9th to 16th", "later"};
        for (int r = 0; r < 6; r++)
            if (all[r].objects)
                printf("| %s | %.1f | %.2f | %.1f | %.1f %% | %.1f %% |\n", names[r], all[r].bytes / MB, all[r].objects / 1e6, freed[r].bytes / MB, percent(freed[r].bytes, all[r].bytes),
                    percent(freed[r].objects, all[r].objects));
    }

    // ---- By size: large arrays are few, and whoever replaces one knows that it is dead
    {
        const uint32_t limits[] = {128, 1024, 16 << 10, ~0u};
        const char* names[] = {"up to 128 bytes", "up to 1 KB", "up to 16 KB", "larger"};
        Sum all[4], freed[4];
        vector<Sum> byType(d.names.size());
        for (uint64_t i = 0; i < d.header.objects; i++) {
            const CensusObject& o = d.objects[i];
            if (!isDead(o)) continue;
            int row = 0;
            while (o.size8 * 8ull > limits[row] && row < 3) row++;
            all[row].add(o.size8);
            if (peel.isFreed[i]) freed[row].add(o.size8);
            if (row >= 2) byType[o.type].add(o.size8);
        }
        printf("\n## By size\n\n| Size | garbage MB | objects | freed by counting MB |\n|---|---:|---:|---:|\n");
        for (int r = 0; r < 4; r++) printf("| %s | %.1f | %llu | %.1f |\n", names[r], all[r].bytes / MB, (unsigned long long)all[r].objects, freed[r].bytes / MB);
        printf("\n| Larger than 1 KB | garbage MB | objects |\n|---|---:|---:|\n");
        auto order = orderBy(byType, &Sum::bytes);
        for (int i = 0; i < 20 && byType[order[i]].objects; i++) printf("| `%s` | %.1f | %llu |\n", d.names[order[i]].c_str(), byType[order[i]].bytes / MB, (unsigned long long)byType[order[i]].objects);
    }

    // ---- By the part of the compiler that allocated it
    struct Row { uint64_t allocated = 0, garbage = 0, freed = 0, objects = 0, garbageObjects = 0, freedObjects = 0, held = 0, live = 0; };
    vector<Row> phases(6), types(d.names.size());
    for (uint64_t i = 0; i < d.header.objects; i++) {
        const CensusObject& o = d.objects[i];
        if (o.birth > until) continue;
        uint64_t bytes = o.size8 * 8ull;
        for (Row* row : {&phases[o.phase], &types[o.type]}) {
            row->allocated += bytes, row->objects++;
            if (!isDead(o)) row->live += bytes;
            else if (row->garbage += bytes, row->garbageObjects++; peel.isFreed[i]) row->freed += bytes, row->freedObjects++;
            else row->held += bytes;
        }
    }
    printf("\n## By phase\n\n| Allocated while | MB | garbage MB | freed by counting MB | | garbage objects M | freed | |\n|---|---:|---:|---:|---:|---:|---:|---:|\n");
    for (int p = 0; p < 6; p++)
        if (Row& r = phases[p]; r.objects)
            printf("| %s | %.1f | %.1f | %.1f | %.1f %% | %.2f | %.2f | %.1f %% |\n", Phases[p], r.allocated / MB, r.garbage / MB, r.freed / MB, percent(r.freed, r.garbage), r.garbageObjects / 1e6,
                r.freedObjects / 1e6, percent(r.freedObjects, r.garbageObjects));
    auto table = [&](const char* title, uint64_t Row::*key) {
        printf("\n## %s\n\n| Type | allocated MB | garbage MB | freed by counting MB | | held by cycles MB |\n|---|---:|---:|---:|---:|---:|\n", title);
        auto order = orderBy(types, key);
        for (int i = 0; i < rows && types[order[i]].*key; i++) {
            Row& r = types[order[i]];
            printf("| `%s` | %.1f | %.1f | %.1f | %.0f %% | %.1f |\n", d.names[order[i]].c_str(), r.allocated / MB, r.garbage / MB, r.freed / MB, percent(r.freed, r.garbage), r.held / MB);
        }
    };
    table("Garbage by type", &Row::garbage);
    table("Held by cycles, by type", &Row::held);

    // ---- Cycles
    vector<uint8_t> held(d.header.objects);
    for (uint64_t i = 0; i < d.header.objects; i++) held[i] = isDead(d.objects[i]) && !peel.isFreed[i];
    auto cycles = [&](const Weak& w, const vector<uint8_t>& in) {
        Components c(d, w, in);
        vector<uint8_t> isCycle(c.sums.size());
        for (size_t i = 1; i < c.sums.size(); i++) isCycle[i] = c.sums[i].objects > 1;
        for (uint32_t i = 0; i < d.header.objects; i++) // an object can refer to itself
            for (uint64_t r = d.first[i]; c.of[i] && r < d.first[i + 1]; r++)
                if (d.references[r].to == i && !w.is[d.field[r]]) isCycle[c.of[i]] = 1;
        Sum inCycles, behind;
        vector<Sum> bySize(8);
        for (size_t i = 1; i < c.sums.size(); i++) {
            Sum& s = isCycle[i] ? inCycles : behind;
            s.objects += c.sums[i].objects, s.bytes += c.sums[i].bytes;
            if (!isCycle[i]) continue;
            int size = 0;
            for (uint64_t n = c.sums[i].objects; n >= 10; n /= 10) size++;
            bySize[size].objects++, bySize[size].bytes += c.sums[i].bytes;
        }
        printf("\nIn cycles: %.1f MB in %.2f M objects. Not in one, but held by one: %.1f MB in %.2f M objects.\n\n| Objects in the cycle | cycles | MB |\n|---|---:|---:|\n", inCycles.bytes / MB,
            inCycles.objects / 1e6, behind.bytes / MB, behind.objects / 1e6);
        const char* limits[] = {"up to 9", "10 to 99", "100 to 999", "1,000 to 9,999", "10,000 to 99,999", "100,000 to 999,999", "1,000,000 or more", "more"};
        for (int i = 0; i < 8; i++)
            if (bySize[i].objects) printf("| %s | %llu | %.1f |\n", limits[i], (unsigned long long)bySize[i].objects, bySize[i].bytes / MB);
        auto order = orderBy(c.sums, &Sum::bytes);
        printf("\nThe largest:\n\n| objects | MB | mostly |\n|---:|---:|---|\n");
        for (int i = 0, shown = 0; shown < 6 && i < (int)order.size() && c.sums[order[i]].objects; i++) {
            if (!isCycle[order[i]]) continue;
            shown++;
            vector<Sum> sums(d.names.size());
            for (uint64_t o = 0; o < d.header.objects; o++)
                if (c.of[o] == (uint32_t)order[i]) sums[d.objects[o].type].add(d.objects[o].size8);
            auto top = orderBy(sums, &Sum::bytes);
            printf("| %llu | %.1f |", (unsigned long long)c.sums[order[i]].objects, c.sums[order[i]].bytes / MB);
            for (int t = 0; t < 7 && sums[top[t]].objects; t++) printf(" `%s` %.1f%s", d.names[top[t]].c_str(), sums[top[t]].bytes / MB, t < 6 ? "," : "");
            printf(" |\n");
        }
        // References that are part of cycles
        struct Use { uint64_t references = 0; };
        vector<Use> uses(d.fields.size());
        for (uint32_t i = 0; i < d.header.objects; i++)
            for (uint64_t r = d.first[i]; c.of[i] && r < d.first[i + 1]; r++)
                if (!w.is[d.field[r]] && c.of[d.references[r].to] == c.of[i]) uses[d.field[r]].references++;
        auto fields = orderBy(uses, &Use::references);
        printf("\n| Field that is part of cycles | references |\n|---|---:|\n");
        for (int i = 0; i < rows + 15 && i < (int)fields.size() && uses[fields[i]].references; i++) printf("| `%s` | %llu |\n", d.fields[fields[i]].c_str(), (unsigned long long)uses[fields[i]].references);
        return uses;
    };
    printf("\n## What the cycles are\n");
    auto uses = cycles(none, held);

    auto report = [&](const Weak& w) {
        Peel p(d, w, isDead);
        Peel each(d, w, [&](const CensusObject& o) { return o.death <= until ? o.death : 0; });
        Sum early = tooEarly(d, w, nullptr);
        printf("| `%s` | %.1f | %.1f %% | %.1f %% | %.1f %% | %.1f MB in %llu |\n", w.text.c_str(), p.freed.bytes / MB, percent(p.freed.bytes, p.all.bytes), percent(p.freed.objects, p.all.objects),
            percent(each.freed.bytes, each.all.bytes), early.bytes / MB, (unsigned long long)early.objects);
        return p;
    };
    if (!weak.empty()) {
        printf("\n## If these fields were not counted\n\n\"Too early\": objects in use at the last point to which only such fields lead. They would be freed.\n\n"
               "| Not counted | freed MB | of the bytes | of the objects | with a trace at each point | too early |\n|---|---:|---:|---:|---:|---:|\n");
        report(none);
        for (auto& w : weak) {
            Peel p = report(w);
            if (&w != &weak.back()) continue;
            printf("\nWhat still holds with the last of them:\n");
            for (uint64_t i = 0; i < d.header.objects; i++) held[i] = isDead(d.objects[i]) && !p.isFreed[i];
            cycles(w, held);
            vector<Sum> early(d.names.size());
            tooEarly(d, w, &early);
            printf("\n| Freed too early | objects | MB |\n|---|---:|---:|\n");
            auto order = orderBy(early, &Sum::bytes);
            for (int i = 0; i < 15 && early[order[i]].objects; i++) printf("| `%s` | %llu | %.1f |\n", d.names[order[i]].c_str(), (unsigned long long)early[order[i]].objects, early[order[i]].bytes / MB);
        }
    }
    if (greedy) {
        // Which few fields are enough? Start with all fields that are part of cycles, and count one after the other again, if that loses little.
        vector<int> candidates;
        for (int f : orderBy(uses, &std::remove_reference_t<decltype(uses[0])>::references)) if (uses[f].references) candidates.push_back(f);
        printf("\n## Fields that have to be weak: %zu are part of cycles\n\n", candidates.size());
        Weak w(d, "");
        for (int f : candidates) w.is[f] = 1;
        uint64_t best = Peel(d, w, isDead).freed.bytes;
        printf("All of them: %.1f %%\n", percent(best, peel.all.bytes));
        uint64_t allowed = peel.all.bytes / 1000 * greedy / (candidates.size() + 1) ;
        for (size_t i = candidates.size(); i-- > 0;) { // the rare ones first
            w.is[candidates[i]] = 0;
            uint64_t now = Peel(d, w, isDead).freed.bytes;
            if (now + allowed >= best) best = now;
            else w.is[candidates[i]] = 1;
        }
        string list;
        for (int f : candidates) if (w.is[f]) list += (list.empty() ? "" : ",") + d.fields[f];
        w.text = list;
        printf("Enough: %s\n\n| Not counted | freed MB | of the bytes | of the objects | with a trace at each point | too early |\n|---|---:|---:|---:|---:|---:|\n", list.c_str());
        report(w);
    }
    return 0;
}
