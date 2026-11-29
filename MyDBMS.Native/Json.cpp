#include "Json.h"

#include <cmath>
#include <cstdlib>
#include <iomanip>
#include <limits>
#include <sstream>
#include <stdexcept>

namespace mydbms::json {

Value Value::Null() { return {}; }
Value Value::Boolean(bool value) { Value v; v.kind = Kind::Boolean; v.booleanValue = value; return v; }
Value Value::Number(std::string value) { Value v; v.kind = Kind::Number; v.text = std::move(value); return v; }
Value Value::Number(std::int64_t value) { return Number(std::to_string(value)); }
Value Value::Number(double value) {
    std::ostringstream stream;
    stream << std::setprecision(std::numeric_limits<double>::max_digits10) << value;
    return Number(stream.str());
}
Value Value::String(std::string value) { Value v; v.kind = Kind::String; v.text = std::move(value); return v; }
Value Value::Array() { Value v; v.kind = Kind::Array; return v; }
Value Value::Object() { Value v; v.kind = Kind::Object; return v; }

bool Value::asBool(bool fallback) const { return kind == Kind::Boolean ? booleanValue : fallback; }
std::int64_t Value::asInt64(std::int64_t fallback) const {
    if (kind != Kind::Number) return fallback;
    try { return std::stoll(text); } catch (...) { return fallback; }
}
double Value::asDouble(double fallback) const {
    if (kind != Kind::Number) return fallback;
    try { return std::stod(text); } catch (...) { return fallback; }
}
std::string Value::asString(const std::string& fallback) const {
    return kind == Kind::String ? text : fallback;
}
const Value* Value::get(const std::string& key) const {
    if (kind != Kind::Object) return nullptr;
    auto it = object.find(key);
    if (it != object.end()) return &it->second;
    for (const auto& pair : object) {
        if (pair.first.size() == key.size()) {
            bool same = true;
            for (std::size_t i = 0; i < key.size(); ++i) {
                const auto a = static_cast<unsigned char>(pair.first[i]);
                const auto b = static_cast<unsigned char>(key[i]);
                if (std::tolower(a) != std::tolower(b)) { same = false; break; }
            }
            if (same) return &pair.second;
        }
    }
    return nullptr;
}
Value* Value::get(const std::string& key) {
    if (kind != Kind::Object) return nullptr;
    auto it = object.find(key);
    if (it != object.end()) return &it->second;
    for (auto& pair : object) {
        if (pair.first.size() == key.size()) {
            bool same = true;
            for (std::size_t i = 0; i < key.size(); ++i) {
                const auto a = static_cast<unsigned char>(pair.first[i]);
                const auto b = static_cast<unsigned char>(key[i]);
                if (std::tolower(a) != std::tolower(b)) { same = false; break; }
            }
            if (same) return &pair.second;
        }
    }
    return nullptr;
}

namespace {
class Parser {
public:
    explicit Parser(const std::string& input) : input_(input) {}
    Value ParseDocument() {
        SkipWhitespace();
        Value value = ParseValue();
        SkipWhitespace();
        if (position_ != input_.size()) Fail("Unexpected trailing characters");
        return value;
    }
private:
    const std::string& input_;
    std::size_t position_{ 0 };

    [[noreturn]] void Fail(const std::string& message) const {
        throw std::runtime_error("JSON parse error at byte " + std::to_string(position_) + ": " + message);
    }
    void SkipWhitespace() {
        while (position_ < input_.size() && (input_[position_] == ' ' || input_[position_] == '\t' || input_[position_] == '\r' || input_[position_] == '\n')) ++position_;
    }
    char Peek() const { return position_ < input_.size() ? input_[position_] : '\0'; }
    char Take() { if (position_ >= input_.size()) Fail("Unexpected end"); return input_[position_++]; }
    bool Consume(char ch) { if (Peek() == ch) { ++position_; return true; } return false; }

    Value ParseValue() {
        SkipWhitespace();
        switch (Peek()) {
        case '{': return ParseObject();
        case '[': return ParseArray();
        case '"': return Value::String(ParseString());
        case 't': ParseLiteral("true"); return Value::Boolean(true);
        case 'f': ParseLiteral("false"); return Value::Boolean(false);
        case 'n': ParseLiteral("null"); return Value::Null();
        default: if (Peek() == '-' || (Peek() >= '0' && Peek() <= '9')) return ParseNumber();
        }
        Fail("Expected value");
    }
    Value ParseObject() {
        Take();
        Value result = Value::Object();
        SkipWhitespace();
        if (Consume('}')) return result;
        while (true) {
            SkipWhitespace();
            if (Peek() != '"') Fail("Expected object key");
            std::string key = ParseString();
            SkipWhitespace();
            if (!Consume(':')) Fail("Expected ':'");
            result.object[key] = ParseValue();
            SkipWhitespace();
            if (Consume('}')) break;
            if (!Consume(',')) Fail("Expected ',' or '}'");
        }
        return result;
    }
    Value ParseArray() {
        Take();
        Value result = Value::Array();
        SkipWhitespace();
        if (Consume(']')) return result;
        while (true) {
            result.array.push_back(ParseValue());
            SkipWhitespace();
            if (Consume(']')) break;
            if (!Consume(',')) Fail("Expected ',' or ']'");
        }
        return result;
    }
    static void AppendUtf8(std::string& out, std::uint32_t cp) {
        if (cp <= 0x7F) out.push_back(static_cast<char>(cp));
        else if (cp <= 0x7FF) {
            out.push_back(static_cast<char>(0xC0 | (cp >> 6)));
            out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
        } else if (cp <= 0xFFFF) {
            out.push_back(static_cast<char>(0xE0 | (cp >> 12)));
            out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
            out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
        } else {
            out.push_back(static_cast<char>(0xF0 | (cp >> 18)));
            out.push_back(static_cast<char>(0x80 | ((cp >> 12) & 0x3F)));
            out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
            out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
        }
    }
    std::uint32_t ParseHex4() {
        std::uint32_t value = 0;
        for (int i = 0; i < 4; ++i) {
            const char ch = Take();
            value <<= 4;
            if (ch >= '0' && ch <= '9') value |= static_cast<std::uint32_t>(ch - '0');
            else if (ch >= 'a' && ch <= 'f') value |= static_cast<std::uint32_t>(ch - 'a' + 10);
            else if (ch >= 'A' && ch <= 'F') value |= static_cast<std::uint32_t>(ch - 'A' + 10);
            else Fail("Invalid unicode escape");
        }
        return value;
    }
    std::string ParseString() {
        if (Take() != '"') Fail("Expected string");
        std::string out;
        while (true) {
            const char ch = Take();
            if (ch == '"') break;
            if (static_cast<unsigned char>(ch) < 0x20) Fail("Control character in string");
            if (ch != '\\') { out.push_back(ch); continue; }
            const char escaped = Take();
            switch (escaped) {
            case '"': out.push_back('"'); break;
            case '\\': out.push_back('\\'); break;
            case '/': out.push_back('/'); break;
            case 'b': out.push_back('\b'); break;
            case 'f': out.push_back('\f'); break;
            case 'n': out.push_back('\n'); break;
            case 'r': out.push_back('\r'); break;
            case 't': out.push_back('\t'); break;
            case 'u': {
                std::uint32_t cp = ParseHex4();
                if (cp >= 0xD800 && cp <= 0xDBFF) {
                    if (Take() != '\\' || Take() != 'u') Fail("Expected low surrogate");
                    const std::uint32_t low = ParseHex4();
                    if (low < 0xDC00 || low > 0xDFFF) Fail("Invalid low surrogate");
                    cp = 0x10000 + ((cp - 0xD800) << 10) + (low - 0xDC00);
                }
                AppendUtf8(out, cp);
                break;
            }
            default: Fail("Invalid escape sequence");
            }
        }
        return out;
    }
    Value ParseNumber() {
        const std::size_t start = position_;
        Consume('-');
        if (Consume('0')) { }
        else {
            if (Peek() < '1' || Peek() > '9') Fail("Invalid number");
            while (Peek() >= '0' && Peek() <= '9') ++position_;
        }
        if (Consume('.')) {
            if (Peek() < '0' || Peek() > '9') Fail("Invalid fractional part");
            while (Peek() >= '0' && Peek() <= '9') ++position_;
        }
        if (Peek() == 'e' || Peek() == 'E') {
            ++position_;
            if (Peek() == '+' || Peek() == '-') ++position_;
            if (Peek() < '0' || Peek() > '9') Fail("Invalid exponent");
            while (Peek() >= '0' && Peek() <= '9') ++position_;
        }
        return Value::Number(input_.substr(start, position_ - start));
    }
    void ParseLiteral(const char* literal) {
        for (const char* p = literal; *p; ++p) if (Take() != *p) Fail("Invalid literal");
    }
};

void AppendQuoted(std::string& out, const std::string& input) {
    out.push_back('"');
    out += Escape(input);
    out.push_back('"');
}
void SerializeInto(std::string& out, const Value& value) {
    switch (value.kind) {
    case Value::Kind::Null: out += "null"; break;
    case Value::Kind::Boolean: out += value.booleanValue ? "true" : "false"; break;
    case Value::Kind::Number: out += value.text.empty() ? "0" : value.text; break;
    case Value::Kind::String: AppendQuoted(out, value.text); break;
    case Value::Kind::Array:
        out.push_back('[');
        for (std::size_t i = 0; i < value.array.size(); ++i) {
            if (i) out.push_back(',');
            SerializeInto(out, value.array[i]);
        }
        out.push_back(']');
        break;
    case Value::Kind::Object: {
        out.push_back('{');
        bool first = true;
        for (const auto& pair : value.object) {
            if (!first) out.push_back(',');
            first = false;
            AppendQuoted(out, pair.first);
            out.push_back(':');
            SerializeInto(out, pair.second);
        }
        out.push_back('}');
        break;
    }
    }
}
} // namespace

Value Parse(const std::string& input) { return Parser(input).ParseDocument(); }
std::string Stringify(const Value& value) { std::string output; SerializeInto(output, value); return output; }
std::string Escape(const std::string& input) {
    std::string out;
    for (unsigned char ch : input) {
        switch (ch) {
        case '"': out += "\\\""; break;
        case '\\': out += "\\\\"; break;
        case '\b': out += "\\b"; break;
        case '\f': out += "\\f"; break;
        case '\n': out += "\\n"; break;
        case '\r': out += "\\r"; break;
        case '\t': out += "\\t"; break;
        default:
            if (ch < 0x20) {
                const char* hex = "0123456789abcdef";
                out += "\\u00";
                out.push_back(hex[(ch >> 4) & 0xF]);
                out.push_back(hex[ch & 0xF]);
            } else out.push_back(static_cast<char>(ch));
        }
    }
    return out;
}
bool Equals(const Value& left, const Value& right) {
    if (left.kind != right.kind) {
        if (left.kind == Value::Kind::Number && right.kind == Value::Kind::Number)
            return left.asDouble() == right.asDouble();
        return false;
    }
    switch (left.kind) {
    case Value::Kind::Null: return true;
    case Value::Kind::Boolean: return left.booleanValue == right.booleanValue;
    case Value::Kind::Number:
        if (left.text.find_first_of(".eE") == std::string::npos && right.text.find_first_of(".eE") == std::string::npos)
            return left.asInt64() == right.asInt64();
        return left.asDouble() == right.asDouble();
    case Value::Kind::String: return left.text == right.text;
    case Value::Kind::Array:
        if (left.array.size() != right.array.size()) return false;
        for (std::size_t i = 0; i < left.array.size(); ++i) if (!Equals(left.array[i], right.array[i])) return false;
        return true;
    case Value::Kind::Object:
        if (left.object.size() != right.object.size()) return false;
        for (const auto& pair : left.object) {
            auto it = right.object.find(pair.first);
            if (it == right.object.end() || !Equals(pair.second, it->second)) return false;
        }
        return true;
    }
    return false;
}

} // namespace mydbms::json
