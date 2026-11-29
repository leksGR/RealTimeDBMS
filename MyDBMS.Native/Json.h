#pragma once
#include <cstdint>
#include <map>
#include <string>
#include <vector>

namespace mydbms::json {

struct Value {
    enum class Kind { Null, Boolean, Number, String, Array, Object } kind{ Kind::Null };
    bool booleanValue{ false };
    std::string text;
    std::vector<Value> array;
    std::map<std::string, Value> object;

    static Value Null();
    static Value Boolean(bool value);
    static Value Number(std::string value);
    static Value Number(std::int64_t value);
    static Value Number(double value);
    static Value String(std::string value);
    static Value Array();
    static Value Object();

    bool isNull() const { return kind == Kind::Null; }
    bool asBool(bool fallback = false) const;
    std::int64_t asInt64(std::int64_t fallback = 0) const;
    double asDouble(double fallback = 0.0) const;
    std::string asString(const std::string& fallback = {}) const;
    const Value* get(const std::string& key) const;
    Value* get(const std::string& key);
};

Value Parse(const std::string& input);
std::string Stringify(const Value& value);
std::string Escape(const std::string& input);
bool Equals(const Value& left, const Value& right);

} // namespace mydbms::json
