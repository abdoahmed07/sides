// Tests for the airport logic. Run them with: make test
//
// Planes are built by hand with a fixed fuel level and runway time, so no test
// depends on rand(). The full simulation only runs with a fixed seed.

#include "Airport.h"
#include "Simulation.h"
#include <cstdio>
#include <iostream>
#include <sstream>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

static int checks = 0, failures = 0;

#define CHECK(cond) do { ++checks; if (!(cond)) { ++failures; \
    std::printf("FAIL %s:%d  %s\n", __FILE__, __LINE__, #cond); } } while (0)

static Plane arrival(int id, int fuel, int joinedAt, int runwayMinutes = 5) {
    Plane p{};
    p.id              = id;
    p.flightNumber    = "AR" + std::to_string(id);
    p.fuelLevel       = fuel;
    p.type            = PlaneType::ARRIVING;
    p.status          = PlaneStatus::IN_QUEUE;
    p.queueEntryTime  = joinedAt;
    p.runwayStartTime = -1;
    p.completionTime  = -1;
    p.runwayDuration  = runwayMinutes;
    return p;
}

static Plane departure(int id, int joinedAt, int runwayMinutes = 3) {
    Plane p = arrival(id, 100, joinedAt, runwayMinutes);
    p.flightNumber = "DE" + std::to_string(id);
    p.type         = PlaneType::DEPARTING;
    return p;
}

// Ids of the planes waiting to land, first in line first
static std::vector<int> landingOrder(const Airport& a) {
    std::vector<int> ids;
    a.forEachArrival([&](const Plane& p) { ids.push_back(p.id); });
    return ids;
}

// Id of the plane on a runway, or -1 when the runway is free
static int onRunway(const Airport& a, int runway = 0) {
    const Runway& r = a.runways()[runway];
    return r.hasPlane() ? r.currentPlane().id : -1;
}

static void queueIsFirstInFirstOut() {
    Queue<int> q;
    CHECK(q.isEmpty());
    q.enqueue(1);
    q.enqueue(2);
    q.enqueue(3);
    CHECK(q.size() == 3);
    CHECK(q.dequeue() == 1);
    CHECK(q.dequeue() == 2);
    q.enqueue(4);
    CHECK(q.dequeue() == 3);
    CHECK(q.dequeue() == 4);
    CHECK(q.isEmpty());

    bool threw = false;
    try { q.dequeue(); } catch (const std::runtime_error&) { threw = true; }
    CHECK(threw);
}

static void priorityQueueKeepsOrder() {
    // Lowest number first. Equal numbers keep the order they joined in.
    PriorityQueue<std::pair<int, char>> q([](const auto& a, const auto& b) { return a.first < b.first; });
    q.enqueue({2, 'a'});
    q.enqueue({1, 'b'});
    q.enqueue({2, 'c'});
    q.enqueue({0, 'd'});
    q.enqueue({1, 'e'});
    std::string order;
    while (!q.isEmpty()) order += q.dequeue().second;
    CHECK(order == "dbeac");

    bool threw = false;
    try { q.dequeue(); } catch (const std::runtime_error&) { threw = true; }
    CHECK(threw);
}

static void fuelRules() {
    Plane p = arrival(1, 2, 0);
    p.burnFuel();
    p.burnFuel();
    p.burnFuel();
    CHECK(p.fuelLevel == 0);                  // never goes below 0

    CHECK(arrival(1, 19, 0).isEmergency());
    CHECK(!arrival(1, 20, 0).isEmergency());
    CHECK(arrival(1, 20, 0).isLowFuel());
    CHECK(arrival(1, 39, 0).isLowFuel());
    CHECK(!arrival(1, 40, 0).isLowFuel());

    CHECK(arrival(1, 10, 0).priority() == 0);
    CHECK(arrival(1, 30, 0).priority() == 1);
    CHECK(arrival(1, 90, 0).priority() == 2);

    Plane d = departure(2, 0);
    d.fuelLevel = 5;                          // departures never jump the line
    CHECK(d.priority() == 2);
}

static void arrivalsGoBeforeDepartures() {
    Airport a("Test", 1);
    a.addDeparture(departure(1, 0));          // joins first
    a.addArrival(arrival(2, 90, 0));
    a.step(0);
    CHECK(onRunway(a) == 2);
    CHECK(a.departureQueueSize() == 1);
}

static void departuresUseAFreeRunway() {
    Airport a("Test", 2);
    a.addArrival(arrival(1, 90, 0));
    a.addDeparture(departure(2, 0));
    a.step(0);
    CHECK(onRunway(a, 0) == 1);
    CHECK(onRunway(a, 1) == 2);
}

static void urgentPlanesJoinNearTheFront() {
    Airport a("Test", 1);
    a.addArrival(arrival(1, 90, 0, 10));      // takes the runway
    a.step(0);
    a.addArrival(arrival(2, 80, 1));
    a.addArrival(arrival(3, 30, 1));
    a.addArrival(arrival(4, 15, 1));
    CHECK(landingOrder(a) == std::vector<int>({4, 3, 2}));
}

static void planeThatRunsLowWhileWaitingMovesUp() {
    Airport a("Test", 1);
    a.addArrival(arrival(1, 99, 0, 25));      // keeps the runway busy until minute 25
    a.step(0);
    a.addArrival(arrival(2, 95, 1));
    a.addArrival(arrival(3, 40, 1));          // same group as plane 2 for now, so it lines up behind it

    a.step(1);                                // plane 3 burns down to 39%: low fuel
    CHECK(landingOrder(a) == std::vector<int>({3, 2}));

    int t = 2;
    while (onRunway(a) == 1) a.step(t++);
    CHECK(onRunway(a) == 3);                  // at 15% it lands before plane 2
}

static void planeOutOfFuelNeverLands() {
    Airport a("Test", 1);
    a.addArrival(arrival(1, 99, 0, 5));
    a.step(0);
    a.addArrival(arrival(2, 3, 1));           // empty after 3 minutes of waiting
    for (int t = 1; t <= 5; ++t) a.step(t);
    CHECK(a.stats().planesRejected == 1);
    CHECK(a.stats().completedLandings == 1);  // only plane 1
    CHECK(a.arrivalQueueSize() == 0);
    CHECK(onRunway(a) == -1);
}

static void runwayTimesAndWaits() {
    Airport a("Test", 1);
    a.addArrival(arrival(1, 15, 0, 3));       // an emergency, 3 minutes on the runway
    a.addArrival(arrival(2, 90, 0, 3));
    a.step(0);                                // plane 1 starts landing at minute 0
    a.step(1);
    a.step(2);
    CHECK(a.stats().completedLandings == 0);
    a.step(3);                                // plane 1 is down, plane 2 starts
    CHECK(a.stats().completedLandings == 1);
    CHECK(a.stats().emergenciesHandled == 1);
    CHECK(onRunway(a) == 2);
    for (int t = 4; t <= 6; ++t) a.step(t);
    CHECK(a.stats().completedLandings == 2);
    CHECK(a.stats().maxWaitTime == 3);        // plane 2 waited from minute 0 to minute 3
    CHECK(a.stats().averageWait() == 1.5);
}

// Runs the whole simulation and returns everything it printed
static std::string runWithSeed(unsigned seed, Stats* stats = nullptr) {
    SimConfig cfg;
    cfg.numRunways    = 1;
    cfg.duration      = 60;
    cfg.arrivalRate   = 6;
    cfg.departureRate = 4;
    cfg.fastMode      = true;
    cfg.seed          = seed;

    std::ostringstream out;
    std::streambuf* terminal = std::cout.rdbuf(out.rdbuf());
    Simulation sim(cfg);
    sim.run();
    std::cout.rdbuf(terminal);

    if (stats) *stats = sim.stats();
    return out.str();
}

static void sameSeedSameRun() {
    Stats s;
    std::string first = runWithSeed(42, &s);
    CHECK(s.totalArrivals > 0);
    CHECK(s.totalDepartures > 0);
    CHECK(runWithSeed(42) == first);
    CHECK(runWithSeed(7) != first);
}

int main() {
    queueIsFirstInFirstOut();
    priorityQueueKeepsOrder();
    fuelRules();
    arrivalsGoBeforeDepartures();
    departuresUseAFreeRunway();
    urgentPlanesJoinNearTheFront();
    planeThatRunsLowWhileWaitingMovesUp();
    planeOutOfFuelNeverLands();
    runwayTimesAndWaits();
    sameSeedSameRun();

    std::printf("%d checks, %d failed\n", checks, failures);
    return failures == 0 ? 0 : 1;
}
