#pragma once

#include <algorithm>
#include <chrono>
#include <cstdint>
#include <string>
#include <vector>

namespace mydbms::realtime {

inline std::int64_t UnixMillisecondsNow() {
    return std::chrono::duration_cast<std::chrono::milliseconds>(
        std::chrono::system_clock::now().time_since_epoch()).count();
}

struct ScheduledTask {
    std::string id;
    std::int64_t deadlineUnixMs{0};
    int priority{0};
    std::int64_t estimatedExecutionMs{0};
    std::uint64_t sequence{0};
};

struct DispatchResult {
    ScheduledTask task;
    std::int64_t startedUnixMs{0};
    std::int64_t finishedUnixMs{0};
    std::int64_t latenessMs{0};
    bool deadlineMet{false};
};

class EdfScheduler {
public:
    void Submit(ScheduledTask task) {
        task.sequence = nextSequence_++;
        queue_.push_back(std::move(task));
        ++submitted_;
    }

    bool DispatchNext(DispatchResult& result, std::int64_t now = UnixMillisecondsNow()) {
        if (queue_.empty()) return false;
        auto selected = std::min_element(queue_.begin(), queue_.end(),
            [](const ScheduledTask& a, const ScheduledTask& b) {
                if (a.deadlineUnixMs != b.deadlineUnixMs) return a.deadlineUnixMs < b.deadlineUnixMs;
                if (a.priority != b.priority) return a.priority > b.priority;
                return a.sequence < b.sequence;
            });
        result.task = *selected;
        queue_.erase(selected);
        // Model a single non-preemptive execution lane. If an earlier dispatch
        // reserved time in the future, the next task starts after that workload.
        result.startedUnixMs = std::max(now, availableAtUnixMs_);
        result.finishedUnixMs = result.startedUnixMs + result.task.estimatedExecutionMs;
        availableAtUnixMs_ = result.finishedUnixMs;
        result.latenessMs = std::max<std::int64_t>(0, result.finishedUnixMs - result.task.deadlineUnixMs);
        result.deadlineMet = result.latenessMs == 0;
        ++completed_;
        if (!result.deadlineMet) ++missed_;
        totalLatenessMs_ += result.latenessMs;
        maxLatenessMs_ = std::max(maxLatenessMs_, result.latenessMs);
        return true;
    }

    std::size_t QueueSize() const { return queue_.size(); }
    std::uint64_t Submitted() const { return submitted_; }
    std::uint64_t Completed() const { return completed_; }
    std::uint64_t Missed() const { return missed_; }
    std::int64_t MaxLatenessMs() const { return maxLatenessMs_; }
    double AverageLatenessMs() const { return completed_ ? static_cast<double>(totalLatenessMs_) / completed_ : 0.0; }
    void ClearQueue() { queue_.clear(); }

private:
    std::vector<ScheduledTask> queue_;
    std::uint64_t nextSequence_{1};
    std::uint64_t submitted_{0};
    std::uint64_t completed_{0};
    std::uint64_t missed_{0};
    std::int64_t totalLatenessMs_{0};
    std::int64_t maxLatenessMs_{0};
    std::int64_t availableAtUnixMs_{0};
};

} // namespace mydbms::realtime
