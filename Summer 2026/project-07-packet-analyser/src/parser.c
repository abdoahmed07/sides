/*
 * Packet parsers — extract structured information from raw bytes
 * The key thing: everything on the network is big-endian, x86 is little-endian,
 * so I have to call ntohs() and ntohl() to convert multi-byte fields
 */

#include <stdio.h>
#include <string.h>
#include <arpa/inet.h>

#include "parser.h"
#include "headers.h"

int parse_ethernet(const u_char* packet, uint32_t caplen, PacketInfo* info) {
    if (caplen < ETHERNET_HEADER_LEN) return 0;

    const EthernetHeader* eth = (const EthernetHeader*)packet;

    memcpy(info->src_mac, eth->src_mac, 6);
    memcpy(info->dst_mac, eth->dst_mac, 6);
    info->ethertype = ntohs(eth->ethertype);

    // Only handle IPv4 for now — I could add IPv6 (0x86DD) and ARP (0x0806) later
    info->is_ip = (info->ethertype == 0x0800);
    return 1;
}

int parse_ip(const u_char* packet, uint32_t caplen, PacketInfo* info) {
    if (caplen < 20) return 0; // minimum IP header size

    const IPv4Header* ip = (const IPv4Header*)packet;

    // IHL (Internet Header Length) is in 32-bit words — multiply by 4 to get bytes
    int header_len = (ip->version_ihl & 0x0F) * 4;
    // A broken packet can claim less than the minimum, or more than was captured
    if (header_len < 20 || (uint32_t)header_len > caplen) return 0;
    info->ip_header_len = header_len;
    info->ttl = ip->ttl;
    info->protocol = ip->protocol;

    // Convert raw uint32 addresses to dotted decimal strings
    struct in_addr src_addr, dst_addr;
    src_addr.s_addr = ip->src_addr;
    dst_addr.s_addr = ip->dst_addr;
    inet_ntop(AF_INET, &src_addr, info->src_ip, INET_ADDRSTRLEN);
    inet_ntop(AF_INET, &dst_addr, info->dst_ip, INET_ADDRSTRLEN);

    info->is_tcp  = (ip->protocol == 6);
    info->is_udp  = (ip->protocol == 17);
    info->is_icmp = (ip->protocol == 1);

    return 1;
}

int parse_tcp(const u_char* packet, uint32_t caplen, PacketInfo* info) {
    if (caplen < 20) return 0;

    const TCPHeader* tcp = (const TCPHeader*)packet;

    info->src_port = ntohs(tcp->src_port);
    info->dst_port = ntohs(tcp->dst_port);
    info->tcp_flags = tcp->flags;
    info->tcp_header_len = ((tcp->data_offset >> 4) & 0x0F) * 4; // same as IHL: words -> bytes

    return 1;
}

int parse_udp(const u_char* packet, uint32_t caplen, PacketInfo* info) {
    if (caplen < UDP_HEADER_LEN) return 0;

    const UDPHeader* udp = (const UDPHeader*)packet;
    info->src_port = ntohs(udp->src_port);
    info->dst_port = ntohs(udp->dst_port);

    return 1;
}

/*
 * DNS query parser — decodes the compressed domain name format
 * DNS names are encoded as length-prefixed labels: [3]www[6]google[3]com[0]
 * I decode this into a normal dotted string like "www.google.com"
 */
int parse_dns(const u_char* packet, uint32_t caplen, PacketInfo* info) {
    if (caplen < DNS_HEADER_LEN) return 0;

    const DNSHeader* dns = (const DNSHeader*)packet;
    info->dns_is_response = (ntohs(dns->flags) & 0x8000) != 0;

    if (ntohs(dns->qdcount) == 0) return 1; // no questions

    // The question section starts right after the DNS header
    const u_char* pos = packet + DNS_HEADER_LEN;
    const u_char* end = packet + caplen;
    char* out = info->dns_query;
    int out_remaining = sizeof(info->dns_query) - 1;
    int first_label = 1;

    // Decode each label until we hit the zero-length terminator
    while (pos < end && *pos != 0) {
        int label_len = *pos;
        // Stop at anything that isn't a whole label: labels can't be > 63 bytes,
        // and a capture can end in the middle of one
        if (label_len > 63 || label_len >= end - pos) break;
        pos++;

        if (!first_label && out_remaining > 0) {
            *out++ = '.';
            out_remaining--;
        }
        first_label = 0;

        int copy_len = label_len < out_remaining ? label_len : out_remaining;
        memcpy(out, pos, copy_len);
        out += copy_len;
        out_remaining -= copy_len;
        pos += label_len;
    }
    *out = '\0';

    info->is_dns = 1;

    // If this is a response, try to extract the first A record answer.
    // Only when the question name ended normally, so we know where the answer starts.
    if (info->dns_is_response && ntohs(dns->ancount) > 0 && pos < end && *pos == 0) {
        pos++; // skip the final zero of the question name
        if (end - pos < 4) return 1;
        pos += 4; // skip QTYPE and QCLASS

        // Skip the answer name: labels that end with a zero byte, or with a 2-byte
        // pointer (top two bits set) back to a name earlier in the packet.
        // Real servers almost always send just the pointer.
        while (pos < end && *pos != 0 && *pos <= 63 && *pos < end - pos)
            pos += 1 + *pos;
        if (pos < end && *pos == 0) pos += 1;
        else if (end - pos >= 2 && (*pos & 0xC0) == 0xC0) pos += 2;
        else pos = end; // cut off, or not a name this parser can read

        // Type, class, TTL and data length take 10 bytes. They are read byte by byte
        // because they don't have to be aligned in memory.
        if (end - pos >= 10) {
            uint16_t rtype    = (uint16_t)(pos[0] << 8 | pos[1]);
            uint16_t rdlength = (uint16_t)(pos[8] << 8 | pos[9]);
            pos += 10;
            if (rtype == 1 && rdlength == 4 && end - pos >= 4) { // A record = 4 bytes
                struct in_addr addr;
                memcpy(&addr.s_addr, pos, 4);
                inet_ntop(AF_INET, &addr, info->dns_answer, sizeof(info->dns_answer));
            }
        }
    }

    return 1;
}

// Parse from Ethernet outward: each layer hands off to the next.
// A layer is only parsed when the one before it was captured whole, so a cut-off
// or broken packet stops early instead of reading past its end.
int parse_packet(const u_char* packet, uint32_t caplen, PacketInfo* info) {
    if (!parse_ethernet(packet, caplen, info)) return 0;
    if (!info->is_ip) return 1;

    uint32_t offset = ETHERNET_HEADER_LEN;
    if (!parse_ip(packet + offset, caplen - offset, info)) {
        info->is_ip = 0; // the IP header is cut off or broken, so show a plain Ethernet frame
        return 1;
    }
    offset += info->ip_header_len; // parse_ip checked that the whole header is there

    if (info->is_tcp) {
        parse_tcp(packet + offset, caplen - offset, info);
    } else if (info->is_udp && parse_udp(packet + offset, caplen - offset, info)) {
        // DNS is UDP on port 53
        if (info->src_port == 53 || info->dst_port == 53)
            parse_dns(packet + offset + UDP_HEADER_LEN, caplen - offset - UDP_HEADER_LEN, info);
    }
    return 1;
}
