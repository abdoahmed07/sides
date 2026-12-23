CC     = gcc
CFLAGS = -std=c11 -Wall -Wextra -O2
LDFLAGS = -lpcap
SRCS   = $(wildcard src/*.c)
TARGET = netwatch
TEST   = test_parser

.PHONY: all clean test

all: $(TARGET)

$(TARGET): $(SRCS)
	$(CC) $(CFLAGS) -o $@ $^ $(LDFLAGS)

# The tests need no capture and no sudo. Memory and undefined behaviour checks are on,
# so reading even one byte past the end of a packet stops them.
test: $(TEST)
	./$(TEST)

$(TEST): tests/test_parser.c src/parser.c src/stats.c $(wildcard src/*.h)
	$(CC) $(CFLAGS) -g -fsanitize=address,undefined -Isrc -o $@ tests/test_parser.c src/parser.c src/stats.c

clean:
	rm -f $(TARGET) $(TEST)
	rm -rf $(TEST).dSYM
