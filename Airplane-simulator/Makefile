CXX      := g++
CXXFLAGS := -std=c++17 -Wall -Wextra -O2
TARGET   := airport_sim
TEST     := test_airport
SRCDIR   := src
SRCS     := $(SRCDIR)/main.cpp \
            $(SRCDIR)/Runway.cpp \
            $(SRCDIR)/Airport.cpp \
            $(SRCDIR)/Simulation.cpp
OBJS     := $(SRCS:.cpp=.o)

.PHONY: all clean run test

all: $(TARGET)

$(TARGET): $(OBJS)
	$(CXX) $(CXXFLAGS) -o $@ $^

$(SRCDIR)/%.o: $(SRCDIR)/%.cpp
	$(CXX) $(CXXFLAGS) -c -o $@ $<

run: all
	./$(TARGET)

# The tests use everything except main.cpp, with memory and undefined behaviour checks on
test: $(TEST)
	./$(TEST)

$(TEST): tests/test_airport.cpp $(filter-out $(SRCDIR)/main.cpp,$(SRCS)) $(wildcard $(SRCDIR)/*.h)
	$(CXX) $(CXXFLAGS) -g -fsanitize=address,undefined -I$(SRCDIR) -o $@ tests/test_airport.cpp $(filter-out $(SRCDIR)/main.cpp,$(SRCS))

clean:
	rm -f $(SRCDIR)/*.o $(TARGET) $(TEST)
	rm -rf $(TEST).dSYM
