#pragma once

#include <algorithm>
#include <cstdlib>
#include <memory>
#include <map>
#include <string>
#include <utility>
#include <vector>

namespace mydbms::indexing {

// A compact in-memory B-tree. A key may reference multiple record IDs.
class BTreeIndex {
public:
    explicit BTreeIndex(std::size_t minimumDegree = 4) : degree_(minimumDegree) {}

    void Clear() { root_.reset(); }

    void Insert(const std::string& key, const std::string& recordId) {
        if (!root_) root_ = std::make_unique<Node>();
        if (root_->keys.size() == 2 * degree_ - 1) {
            auto newRoot = std::make_unique<Node>();
            newRoot->leaf = false;
            newRoot->children.push_back(std::move(root_));
            SplitChild(*newRoot, 0);
            root_ = std::move(newRoot);
        }
        InsertNonFull(*root_, key, recordId);
    }

    std::vector<std::string> Search(const std::string& key) const {
        if (!root_) return {};
        return SearchNode(*root_, key);
    }

    std::vector<std::pair<std::string, std::string>> Range(
        const std::string& lower, const std::string& upper) const {
        std::vector<std::pair<std::string, std::string>> result;
        if (root_) RangeNode(*root_, lower, upper, result);
        return result;
    }

    std::size_t KeyCount() const { return CountKeys(root_.get()); }

private:
    struct Node {
        bool leaf{true};
        std::vector<std::string> keys;
        std::vector<std::vector<std::string>> recordIds;
        std::vector<std::unique_ptr<Node>> children;
    };

    std::size_t degree_;
    std::unique_ptr<Node> root_;

    static void AddId(std::vector<std::string>& ids, const std::string& id) {
        if (std::find(ids.begin(), ids.end(), id) == ids.end()) ids.push_back(id);
    }

    void SplitChild(Node& parent, std::size_t childIndex) {
        Node& child = *parent.children.at(childIndex);
        auto right = std::make_unique<Node>();
        right->leaf = child.leaf;
        const std::size_t median = degree_ - 1;
        const std::string promotedKey = child.keys[median];
        auto promotedIds = std::move(child.recordIds[median]);

        right->keys.assign(child.keys.begin() + static_cast<std::ptrdiff_t>(degree_), child.keys.end());
        right->recordIds.assign(
            std::make_move_iterator(child.recordIds.begin() + static_cast<std::ptrdiff_t>(degree_)),
            std::make_move_iterator(child.recordIds.end()));
        child.keys.resize(median);
        child.recordIds.resize(median);

        if (!child.leaf) {
            right->children.assign(
                std::make_move_iterator(child.children.begin() + static_cast<std::ptrdiff_t>(degree_)),
                std::make_move_iterator(child.children.end()));
            child.children.resize(degree_);
        }

        parent.keys.insert(parent.keys.begin() + static_cast<std::ptrdiff_t>(childIndex), promotedKey);
        parent.recordIds.insert(parent.recordIds.begin() + static_cast<std::ptrdiff_t>(childIndex), std::move(promotedIds));
        parent.children.insert(parent.children.begin() + static_cast<std::ptrdiff_t>(childIndex + 1), std::move(right));
    }

    void InsertNonFull(Node& node, const std::string& key, const std::string& recordId) {
        auto it = std::lower_bound(node.keys.begin(), node.keys.end(), key);
        std::size_t index = static_cast<std::size_t>(std::distance(node.keys.begin(), it));
        if (it != node.keys.end() && *it == key) {
            AddId(node.recordIds[index], recordId);
            return;
        }
        if (node.leaf) {
            node.keys.insert(it, key);
            node.recordIds.insert(node.recordIds.begin() + static_cast<std::ptrdiff_t>(index), { recordId });
            return;
        }
        if (node.children[index]->keys.size() == 2 * degree_ - 1) {
            SplitChild(node, index);
            if (node.keys[index] == key) {
                AddId(node.recordIds[index], recordId);
                return;
            }
            if (key > node.keys[index]) ++index;
        }
        InsertNonFull(*node.children[index], key, recordId);
    }

    static std::vector<std::string> SearchNode(const Node& node, const std::string& key) {
        auto it = std::lower_bound(node.keys.begin(), node.keys.end(), key);
        const std::size_t index = static_cast<std::size_t>(std::distance(node.keys.begin(), it));
        if (it != node.keys.end() && *it == key) return node.recordIds[index];
        if (node.leaf) return {};
        return SearchNode(*node.children[index], key);
    }

    static void RangeNode(const Node& node, const std::string& lower, const std::string& upper,
        std::vector<std::pair<std::string, std::string>>& output) {
        for (std::size_t i = 0; i < node.keys.size(); ++i) {
            if (!node.leaf) RangeNode(*node.children[i], lower, upper, output);
            if (node.keys[i] >= lower && node.keys[i] <= upper)
                for (const auto& id : node.recordIds[i]) output.emplace_back(node.keys[i], id);
        }
        if (!node.leaf) RangeNode(*node.children.back(), lower, upper, output);
    }

    static std::size_t CountKeys(const Node* node) {
        if (!node) return 0;
        std::size_t count = node->keys.size();
        for (const auto& child : node->children) count += CountKeys(child.get());
        return count;
    }
};

// T-tree bulk-built index for main-memory lookups.
// Each node stores a sorted block of key -> RecordId entries and has at most
// two children. Search compares the target with the node's minimum/maximum.
// Internal nodes are filled to capacity; leaf/half-leaf nodes may be smaller.
// The current DBMS rebuilds this in-memory tree from the authoritative table
// after mutations instead of applying the classic local T-tree update algorithm.
class TTreeIndex {
public:
    explicit TTreeIndex(std::size_t nodeCapacity = 8)
        : capacity_(std::max<std::size_t>(4, nodeCapacity)) {}

    void Clear() {
        entries_.clear();
        root_.reset();
        built_ = true;
    }

    void Insert(const std::string& key, const std::string& recordId) {
        AddId(entries_[key], recordId);
        built_ = false;
    }

    bool Erase(const std::string& key, const std::string& recordId) {
        auto found = entries_.find(key);
        if (found == entries_.end()) return false;
        auto& ids = found->second;
        auto id = std::find(ids.begin(), ids.end(), recordId);
        if (id == ids.end()) return false;
        ids.erase(id);
        if (ids.empty()) entries_.erase(found);
        built_ = false;
        return true;
    }

    std::vector<std::string> Search(const std::string& key) const {
        EnsureBuilt();
        const Node* node = root_.get();
        while (node) {
            if (key < node->entries.front().first) {
                node = node->left.get();
            } else if (key > node->entries.back().first) {
                node = node->right.get();
            } else {
                auto it = std::lower_bound(node->entries.begin(), node->entries.end(), key,
                    [](const Entry& entry, const std::string& value) { return entry.first < value; });
                return (it != node->entries.end() && it->first == key) ? it->second : std::vector<std::string>{};
            }
        }
        return {};
    }

    std::vector<std::pair<std::string, std::string>> Range(
        const std::string& lower, const std::string& upper) const {
        EnsureBuilt();
        std::vector<std::pair<std::string, std::string>> result;
        if (lower > upper) return result;
        RangeNode(root_.get(), lower, upper, result);
        return result;
    }

    std::size_t KeyCount() const { return entries_.size(); }
    std::size_t NodeCount() const {
        EnsureBuilt();
        return CountNodes(root_.get());
    }
    bool Validate() const {
        EnsureBuilt();
        int height = 0;
        return ValidateNode(root_.get(), nullptr, nullptr, height);
    }

private:
    using Entry = std::pair<std::string, std::vector<std::string>>;
    struct Node {
        std::vector<Entry> entries;
        std::unique_ptr<Node> left;
        std::unique_ptr<Node> right;
    };

    std::size_t capacity_;
    std::map<std::string, std::vector<std::string>> entries_;
    mutable std::unique_ptr<Node> root_;
    mutable bool built_{true};

    static void AddId(std::vector<std::string>& ids, const std::string& id) {
        if (std::find(ids.begin(), ids.end(), id) == ids.end()) ids.push_back(id);
    }

    void EnsureBuilt() const {
        if (built_) return;
        std::vector<Entry> sorted;
        sorted.reserve(entries_.size());
        for (const auto& pair : entries_) sorted.push_back(pair);
        root_ = BuildBalanced(sorted, 0, sorted.size());
        built_ = true;
    }

    std::unique_ptr<Node> BuildBalanced(const std::vector<Entry>& sorted,
        std::size_t first, std::size_t last) const {
        const std::size_t count = last - first;
        if (count == 0) return nullptr;

        auto node = std::make_unique<Node>();
        if (count <= capacity_) {
            node->entries.assign(sorted.begin() + static_cast<std::ptrdiff_t>(first),
                sorted.begin() + static_cast<std::ptrdiff_t>(last));
            return node;
        }

        // A non-leaf T-node is kept full. The remaining ordered keys are split
        // evenly between its left and right subtrees to obtain an AVL-balanced shape.
        const std::size_t childCount = count - capacity_;
        const std::size_t leftCount = childCount / 2;
        const std::size_t nodeFirst = first + leftCount;
        const std::size_t nodeLast = nodeFirst + capacity_;
        node->left = BuildBalanced(sorted, first, nodeFirst);
        node->entries.assign(sorted.begin() + static_cast<std::ptrdiff_t>(nodeFirst),
            sorted.begin() + static_cast<std::ptrdiff_t>(nodeLast));
        node->right = BuildBalanced(sorted, nodeLast, last);
        return node;
    }

    static void RangeNode(const Node* node, const std::string& lower, const std::string& upper,
        std::vector<std::pair<std::string, std::string>>& output) {
        if (!node) return;
        const auto& minimum = node->entries.front().first;
        const auto& maximum = node->entries.back().first;
        if (lower < minimum) RangeNode(node->left.get(), lower, upper, output);
        for (const auto& entry : node->entries) {
            if (entry.first >= lower && entry.first <= upper)
                for (const auto& id : entry.second) output.emplace_back(entry.first, id);
        }
        if (upper > maximum) RangeNode(node->right.get(), lower, upper, output);
    }

    static std::size_t CountNodes(const Node* node) {
        return node ? 1 + CountNodes(node->left.get()) + CountNodes(node->right.get()) : 0;
    }

    bool ValidateNode(const Node* node, const std::string* lower, const std::string* upper,
        int& height) const {
        if (!node) { height = 0; return true; }
        if (node->entries.empty() || node->entries.size() > capacity_) return false;
        if ((node->left || node->right) && node->entries.size() != capacity_) return false;
        for (std::size_t i = 0; i < node->entries.size(); ++i) {
            const auto& key = node->entries[i].first;
            if (i > 0 && !(node->entries[i - 1].first < key)) return false;
            if (lower && !(key > *lower)) return false;
            if (upper && !(key < *upper)) return false;
        }
        int leftHeight = 0;
        int rightHeight = 0;
        if (!ValidateNode(node->left.get(), lower, &node->entries.front().first, leftHeight)) return false;
        if (!ValidateNode(node->right.get(), &node->entries.back().first, upper, rightHeight)) return false;
        if (std::abs(leftHeight - rightHeight) > 1) return false;
        height = 1 + std::max(leftHeight, rightHeight);
        return true;
    }
};

} // namespace mydbms::indexing
