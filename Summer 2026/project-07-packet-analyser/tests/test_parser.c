/*
 * Tests for the packet parser and the statistics. Run them with: make test
 *
 * The packets below are written out byte by byte. Each one is parsed from its own
 * buffer of exactly its size, so the address sanitizer stops the tests if the
 * parser reads even one byte past the end of a packet.
 */

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "parser.h"
#include "stats.h"

static int checks = 0, failures = 0;

#define CHECK(cond) do { checks++; if (!(cond)) { failures++; \
    printf("FAIL %s:%d  %s\n", __FILE__, __LINE__, #cond); } } while (0)

// Ethernet (14 bytes), IPv4 (20) and TCP (20): a SYN from 10.0.0.2:49152 to 1.1.1.1:443
static const u_char TCP_SYN[] = {
    0x00,0x11,0x22,0x33,0x44,0x55, 0x66,0x77,0x88,0x99,0xaa,0xbb, 0x08,0x00,
    0x45,0x00,0x00,0x28, 0x00,0x00,0x40,0x00, 0x40,0x06,0x00,0x00, 10,0,0,2, 1,1,1,1,
    0xc0,0x00, 0x01,0xbb, 0,0,0,1, 0,0,0,0, 0x50,0x02, 0xff,0xff, 0x00,0x00, 0x00,0x00,
};

// Ethernet, IPv4, UDP (8 bytes) and DNS: 10.0.0.2 asks 8.8.8.8 for example.com
static const u_char DNS_QUERY[] = {
    0x00,0x11,0x22,0x33,0x44,0x55, 0x66,0x77,0x88,0x99,0xaa,0xbb, 0x08,0x00,
    0x45,0x00,0x00,0x39, 0x00,0x00,0x00,0x00, 0x40,0x11,0x00,0x00, 10,0,0,2, 8,8,8,8,
    0xd4,0x31, 0x00,0x35, 0x00,0x25, 0x00,0x00,
    0x12,0x34, 0x01,0x00, 0x00,0x01, 0x00,0x00, 0x00,0x00, 0x00,0x00,
    7,'e','x','a','m','p','l','e', 3,'c','o','m', 0, 0x00,0x01, 0x00,0x01,
};

// The answer, the way real servers send it: the name in the answer is a 2-byte
// pointer (0xc0 0x0c) back to the name in the question
static const u_char DNS_ANSWER[] = {
    0x66,0x77,0x88,0x99,0xaa,0xbb, 0x00,0x11,0x22,0x33,0x44,0x55, 0x08,0x00,
    0x45,0x00,0x00,0x49, 0x00,0x00,0x00,0x00, 0x40,0x11,0x00,0x00, 8,8,8,8, 10,0,0,2,
    0x00,0x35, 0xd4,0x31, 0x00,0x35, 0x00,0x00,
    0x12,0x34, 0x81,0x80, 0x00,0x01, 0x00,0x01, 0x00,0x00, 0x00,0x00,
    7,'e','x','a','m','p','l','e', 3,'c','o','m', 0, 0x00,0x01, 0x00,0x01,
    0xc0,0x0c, 0x00,0x01, 0x00,0x01, 0x00,0x00,0x0e,0x10, 0x00,0x04, 93,184,216,34,
};

// The same answer with the whole name written out again, which is allowed but rare
static const u_char DNS_ANSWER_FULL_NAME[] = {
    0x66,0x77,0x88,0x99,0xaa,0xbb, 0x00,0x11,0x22,0x33,0x44,0x55, 0x08,0x00,
    0x45,0x00,0x00,0x54, 0x00,0x00,0x00,0x00, 0x40,0x11,0x00,0x00, 8,8,8,8, 10,0,0,2,
    0x00,0x35, 0xd4,0x31, 0x00,0x40, 0x00,0x00,
    0x12,0x34, 0x81,0x80, 0x00,0x01, 0x00,0x01, 0x00,0x00, 0x00,0x00,
    7,'e','x','a','m','p','l','e', 3,'c','o','m', 0, 0x00,0x01, 0x00,0x01,
    7,'e','x','a','m','p','l','e', 3,'c','o','m', 0,
    0x00,0x01, 0x00,0x01, 0x00,0x00,0x0e,0x10, 0x00,0x04, 93,184,216,34,
};

// Parses a packet from its own buffer of exactly len bytes
static int parse(const u_char* bytes, uint32_t len, PacketInfo* info) {
    u_char* copy = malloc(len ? len : 1);
    memcpy(copy, bytes, len);
    memset(info, 0, sizeof *info);
    int ok = parse_packet(copy, len, info);
    free(copy);
    return ok;
}

static void tcpPacket(void) {
    PacketInfo info;
    CHECK(parse(TCP_SYN, sizeof TCP_SYN, &info));
    CHECK(info.is_ip && info.is_tcp && !info.is_udp);
    CHECK(strcmp(info.src_ip, "10.0.0.2") == 0);
    CHECK(strcmp(info.dst_ip, "1.1.1.1") == 0);
    CHECK(info.src_port == 49152);
    CHECK(info.dst_port == 443);
    CHECK(info.tcp_flags == 0x02); // SYN
    CHECK(info.ttl == 64);
    CHECK(info.ip_header_len == 20);
    CHECK(info.tcp_header_len == 20);
}

static void dnsQuery(void) {
    PacketInfo info;
    CHECK(parse(DNS_QUERY, sizeof DNS_QUERY, &info));
    CHECK(info.is_udp && info.is_dns);
    CHECK(!info.dns_is_response);
    CHECK(info.dst_port == 53);
    CHECK(strcmp(info.dns_query, "example.com") == 0);
}

static void dnsAnswer(void) {
    PacketInfo info;
    CHECK(parse(DNS_ANSWER, sizeof DNS_ANSWER, &info));
    CHECK(info.is_dns && info.dns_is_response);
    CHECK(strcmp(info.dns_query, "example.com") == 0);
    CHECK(strcmp(info.dns_answer, "93.184.216.34") == 0);

    CHECK(parse(DNS_ANSWER_FULL_NAME, sizeof DNS_ANSWER_FULL_NAME, &info));
    CHECK(strcmp(info.dns_answer, "93.184.216.34") == 0);
}

// A capture can stop anywhere, so every packet is also parsed cut off at every length
static void cutOffPackets(void) {
    const u_char* packets[] = { TCP_SYN, DNS_QUERY, DNS_ANSWER, DNS_ANSWER_FULL_NAME };
    const uint32_t sizes[]  = { sizeof TCP_SYN, sizeof DNS_QUERY, sizeof DNS_ANSWER, sizeof DNS_ANSWER_FULL_NAME };
    for (int p = 0; p < 4; p++) {
        for (uint32_t len = 0; len < sizes[p]; len++) {
            PacketInfo info;
            CHECK(parse(packets[p], len, &info) == (len >= 14));
            CHECK(strlen(info.dns_query) < sizeof info.dns_query);
        }
    }
}

static void brokenHeaders(void) {
    PacketInfo info;
    u_char bad[sizeof TCP_SYN];

    // The IP header says it is 60 bytes long, but the whole packet is only 54
    memcpy(bad, TCP_SYN, sizeof bad);
    bad[14] = 0x4f;
    CHECK(parse(bad, sizeof bad, &info));
    CHECK(!info.is_tcp);
    CHECK(info.src_port == 0 && info.dst_port == 0);

    // The IP header says it is shorter than the 20 bytes every IP header has
    memcpy(bad, TCP_SYN, sizeof bad);
    bad[14] = 0x44;
    CHECK(parse(bad, sizeof bad, &info));
    CHECK(!info.is_tcp);

    // A label in the DNS name says it is 60 bytes long, but the packet ends first
    u_char dns[sizeof DNS_QUERY];
    memcpy(dns, DNS_QUERY, sizeof dns);
    dns[54] = 60;
    CHECK(parse(dns, sizeof dns, &info));
    CHECK(info.is_dns);
}

// Thousands of packets with random bytes changed and a random length. Nothing to
// compare against: the test is that none of them makes the parser read past the end.
static void randomlyDamagedPackets(void) {
    const u_char* packets[] = { TCP_SYN, DNS_QUERY, DNS_ANSWER, DNS_ANSWER_FULL_NAME };
    const uint32_t sizes[]  = { sizeof TCP_SYN, sizeof DNS_QUERY, sizeof DNS_ANSWER, sizeof DNS_ANSWER_FULL_NAME };
    u_char buf[128];
    srand(1); // fixed seed, so a failure can be repeated
    for (int i = 0; i < 20000; i++) {
        int p = i % 4;
        memcpy(buf, packets[p], sizes[p]);
        for (int n = rand() % 4 + 1; n > 0; n--) buf[rand() % sizes[p]] = (u_char)rand();
        PacketInfo info;
        parse(buf, rand() % (sizes[p] + 1), &info);
        CHECK(strlen(info.dns_query) < sizeof info.dns_query);
    }
}

static void countsByProtocol(void) {
    static Stats s; // static, because the struct is about half a megabyte
    PacketInfo info;
    parse(TCP_SYN, sizeof TCP_SYN, &info);
    update_stats(&s, &info);
    parse(DNS_QUERY, sizeof DNS_QUERY, &info);
    update_stats(&s, &info);
    CHECK(s.total_packets == 2);
    CHECK(s.tcp_packets == 1);
    CHECK(s.udp_packets == 1);
    CHECK(s.dns_queries == 1);
    CHECK(s.src_ip_count == 1); // 10.0.0.2 sent both
    CHECK(s.src_ips[0].packet_count == 2);
    CHECK(s.top_ports[443] == 1);
    CHECK(s.top_ports[53] == 1);
}

static void portCountsKeepGoing(void) {
    static Stats s;
    PacketInfo info = {0};
    info.dst_port = 443;
    for (int i = 0; i < 70000; i++) update_stats(&s, &info);
    CHECK(s.total_packets == 70000);
    CHECK(s.top_ports[443] == 70000);
}

static void knownIpsCountWhenTheTableIsFull(void) {
    static Stats s;
    PacketInfo info = {0};
    info.is_ip = 1;
    for (int i = 0; i < MAX_TRACKED_IPS; i++) {
        snprintf(info.src_ip, sizeof info.src_ip, "10.0.%d.%d", i / 256, i % 256);
        update_stats(&s, &info);
    }
    CHECK(s.src_ip_count == MAX_TRACKED_IPS);

    strcpy(info.src_ip, "10.0.0.0"); // already in the table
    update_stats(&s, &info);
    CHECK(s.src_ips[0].packet_count == 2);

    strcpy(info.src_ip, "192.168.1.1"); // new, and there is no room for it
    update_stats(&s, &info);
    CHECK(s.src_ip_count == MAX_TRACKED_IPS);
}

int main(void) {
    tcpPacket();
    dnsQuery();
    dnsAnswer();
    cutOffPackets();
    brokenHeaders();
    randomlyDamagedPackets();
    countsByProtocol();
    portCountsKeepGoing();
    knownIpsCountWhenTheTableIsFull();

    printf("%d checks, %d failed\n", checks, failures);
    return failures == 0 ? 0 : 1;
}
