#pragma once
#include "headers.h"
#include <pcap.h>

int parse_ethernet(const u_char* packet, uint32_t caplen, PacketInfo* info);
int parse_ip(const u_char* packet, uint32_t caplen, PacketInfo* info);
int parse_tcp(const u_char* packet, uint32_t caplen, PacketInfo* info);
int parse_udp(const u_char* packet, uint32_t caplen, PacketInfo* info);
int parse_dns(const u_char* packet, uint32_t caplen, PacketInfo* info);

// Parse one captured frame from Ethernet outward. Returns 0 if it is too short for Ethernet.
int parse_packet(const u_char* packet, uint32_t caplen, PacketInfo* info);
