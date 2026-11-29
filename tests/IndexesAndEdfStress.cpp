#include "../MyDBMS.Native/Indexes.h"
#include "../MyDBMS.Native/EdfScheduler.h"

#include <algorithm>
#include <cassert>
#include <cstdint>
#include <iostream>
#include <numeric>
#include <random>
#include <string>
#include <vector>

int main() {
    constexpr int keyCount = 50000;
    std::vector<int> order(keyCount);
    std::iota(order.begin(), order.end(), 0);
    std::mt19937 generator(20261125);
    std::shuffle(order.begin(), order.end(), generator);
    const auto keyOf = [](int value) {
        std::string key = std::to_string(value);
        return std::string(5 - key.size(), '0') + key;
    };

    mydbms::indexing::BTreeIndex btree;
    mydbms::indexing::TTreeIndex ttree;
    for (int value : order) {
        const auto key = keyOf(value);
        const auto id = "row-" + key;
        btree.Insert(key, id);
        ttree.Insert(key, id);
    }

    // Exact lookup across all keys.
    for (int value = 0; value < keyCount; ++value) {
        const auto key = keyOf(value);
        const auto expected = std::vector<std::string>{ "row-" + key };
        assert(btree.Search(key) == expected);
        assert(ttree.Search(key) == expected);
    }

    // Non-unique keys may reference more than one RecordId.
    btree.Insert("duplicate", "row-a");
    btree.Insert("duplicate", "row-b");
    ttree.Insert("duplicate", "row-a");
    ttree.Insert("duplicate", "row-b");
    assert(btree.Search("duplicate").size() == 2);
    assert(ttree.Search("duplicate").size() == 2);
    assert(ttree.Validate());
    assert(ttree.Erase("duplicate", "row-a"));
    assert(ttree.Search("duplicate") == std::vector<std::string>{ "row-b" });
    assert(ttree.Validate());

    // Range traversal must return sorted key/RecordId pairs.
    const auto bRange = btree.Range("10000", "10999");
    const auto tRange = ttree.Range("10000", "10999");
    assert(bRange.size() == 1000);
    assert(tRange.size() == 1000);
    assert(std::is_sorted(bRange.begin(), bRange.end()));
    assert(std::is_sorted(tRange.begin(), tRange.end()));

    // EDF: earliest deadline first; subsequent work starts after the previous
    // task's estimated completion on the single non-preemptive lane.
    mydbms::realtime::EdfScheduler scheduler;
    scheduler.Submit({ "later", 5000, 10, 10, 0 });
    scheduler.Submit({ "urgent", 1000, 1, 250, 0 });
    mydbms::realtime::DispatchResult first;
    mydbms::realtime::DispatchResult second;
    assert(scheduler.DispatchNext(first, 1000));
    assert(scheduler.DispatchNext(second, 1000));
    assert(first.task.id == "urgent");
    assert(second.task.id == "later");
    assert(second.startedUnixMs >= first.finishedUnixMs);
    assert(!first.deadlineMet && first.latenessMs == 250);
    assert(scheduler.Submitted() == 2 && scheduler.Completed() == 2);

    // When deadlines are equal, higher numeric priority wins; arrival order
    // is the final deterministic tie-breaker.
    mydbms::realtime::EdfScheduler tieScheduler;
    tieScheduler.Submit({ "low-priority", 9000, 1, 1, 0 });
    tieScheduler.Submit({ "high-priority", 9000, 9, 1, 0 });
    tieScheduler.Submit({ "same-priority-later", 9000, 9, 1, 0 });
    mydbms::realtime::DispatchResult tiedFirst;
    mydbms::realtime::DispatchResult tiedSecond;
    mydbms::realtime::DispatchResult tiedThird;
    assert(tieScheduler.DispatchNext(tiedFirst, 8000));
    assert(tieScheduler.DispatchNext(tiedSecond, 8000));
    assert(tieScheduler.DispatchNext(tiedThird, 8000));
    assert(tiedFirst.task.id == "high-priority");
    assert(tiedSecond.task.id == "same-priority-later");
    assert(tiedThird.task.id == "low-priority");

    std::cout << "PASS: B-Tree/T-Tree 50k random-key lookup, duplicate keys, range traversal, T-Tree erase, EDF deadline/priority/arrival ordering and serial-lane scheduling.\n";
    return 0;
}
