# Выбираем один маршрут IPv4 по умолчанию. Не суммируем виртуальные и физические интерфейсы.
FILENAME == ARGV[1] {
    if ($2 == "00000000" && $8 == "00000000") {
        routes++
        # Требуется RTF_UP (0x1) без RTF_REJECT (0x200).
        if ($4 ~ /^[0-9a-fA-F][014589cCdD][0-9a-fA-F][13579bBdDfF]$/) nic = $1
    }
    next
}
{
    sub(/^[[:space:]]*/, "")
    split($0, parts, ":")
    if (parts[1] != nic) next
    sub(/^[^:]*:/, "")
    if (NF == 16 && $1 ~ /^[0-9]+$/ && $9 ~ /^[0-9]+$/) {
        matches++
        rx = $1
        tx = $9
    }
}
END {
    result = "unavailable"
    if (routes == 1 && nic ~ /^[[:alpha:]][[:alnum:]_.-]*$/ && nic != "lo" && matches == 1 &&
        rx+0 < 4503599627370496 && tx+0 < 4503599627370496) {
        if (before == "") result = nic ":" rx ":" tx
        else if (split(before, start, ":") == 3 && start[1] == nic &&
                 start[2] ~ /^[0-9]+$/ && start[3] ~ /^[0-9]+$/ &&
                 rx+0 >= start[2]+0 && tx+0 >= start[3]+0)
            result = sprintf("%.0f", (rx-start[2]) + (tx-start[3]))
    }
    print result
}
