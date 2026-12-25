// Checks the maths and the materials, and renders one tiny picture.
// Build and run: cmake -B build && cmake --build build && ctest --test-dir build --output-on-failure

#define main render_final_scene // so main.cpp can be used here, with its ray_color()
#include "../src/main.cpp"
#undef main

#include <sstream>

int failed = 0;

#define CHECK(what) \
    if (!(what)) { failed++; std::cout << "FAILED line " << __LINE__ << ": " << #what << "\n"; }

bool near(double a, double b, double allowed = 1e-9) { return std::fabs(a - b) < allowed; }
bool near(const Vec3& a, const Vec3& b, double allowed = 1e-9) { return (a - b).length() < allowed; }

const Vec3 X(1, 0, 0), Y(0, 1, 0), Z(0, 0, 1);
const auto grey = std::make_shared<Lambertian>(Color(0.5, 0.5, 0.5));

void vectors() {
    CHECK(near(dot(Vec3(1, 2, 3), Vec3(4, -5, 6)), 12));
    CHECK(near(cross(X, Y), Z));
    CHECK(near(cross(Y, X), -Z));
    CHECK(near(unit_vector(Vec3(3, 0, 4)), Vec3(0.6, 0, 0.8)));
    CHECK(near(reflect(Vec3(1, -1, 0), Y), Vec3(1, 1, 0)));

    // Snell's law: going into glass, sin(angle) becomes 1.5 times smaller. The length stays 1.
    Vec3 in = unit_vector(Vec3(1, -1, 0));
    Vec3 out = refract(in, Y, 1 / 1.5);
    CHECK(near(out.x(), in.x() / 1.5));
    CHECK(near(out.length(), 1));
    CHECK(out.y() < 0);
    CHECK(near(refract(in, Y, 1.0), in)); // the same material on both sides: straight on
}

void spheres() {
    Sphere ball(Point3(0, 0, -5), 1, grey);
    HitRecord hit;

    CHECK(ball.hit(Ray(Point3(0, 0, 0), -Z), 0.001, infinity, hit));
    CHECK(near(hit.t, 4));
    CHECK(near(hit.p, Point3(0, 0, -4)));
    CHECK(near(hit.normal, Z));
    CHECK(hit.front_face);

    // From the inside it hits the far wall, and the normal still points at the ray
    CHECK(ball.hit(Ray(Point3(0, 0, -5), -Z), 0.001, infinity, hit));
    CHECK(near(hit.t, 1));
    CHECK(near(hit.normal, Z));
    CHECK(!hit.front_face);

    CHECK(!ball.hit(Ray(Point3(0, 0, 0), Z), 0.001, infinity, hit));       // behind the ray
    CHECK(!ball.hit(Ray(Point3(0, 1.01, 0), -Z), 0.001, infinity, hit));   // just past it
    CHECK(!ball.hit(Ray(Point3(0, 0, 0), -Z), 0.001, 3.9, hit));           // too far away

    // With two in a row the nearest one counts, whichever was added first
    for (bool near_first : {true, false}) {
        HittableList world;
        auto far_ball = std::make_shared<Sphere>(Point3(0, 0, -9), 1, grey);
        if (!near_first) world.add(far_ball);
        world.add(std::make_shared<Sphere>(ball));
        if (near_first) world.add(far_ball);
        CHECK(world.hit(Ray(Point3(0, 0, 0), -Z), 0.001, infinity, hit) && near(hit.t, 4));
    }
}

void materials() {
    HitRecord hit;
    hit.p = Point3(0, 0, 0);
    Color colour;
    Ray out;

    Ray slanted(Point3(-1, 1, 0), Vec3(1, -1, 0));
    hit.set_face_normal(slanted, Y);

    // A mirror sends the ray away at the same angle, and takes its share of the light
    CHECK(Metal(Color(0.7, 0.6, 0.5), 0).scatter(slanted, hit, colour, out));
    CHECK(near(unit_vector(out.direction()), unit_vector(Vec3(1, 1, 0))));
    CHECK(near(colour, Color(0.7, 0.6, 0.5)));

    // Matte sends it anywhere, but never into the surface
    for (int i = 0; i < 1000; i++) {
        CHECK(grey->scatter(slanted, hit, colour, out) && dot(out.direction(), Y) >= 0);
    }

    // Glass, straight from above: 4% bounces back, the rest goes straight through
    Dielectric glass(1.5);
    Ray down(Point3(0, 1, 0), -Y);
    hit.set_face_normal(down, Y);
    int back = 0;
    for (int i = 0; i < 100000; i++) {
        glass.scatter(down, hit, colour, out);
        if (near(out.direction(), Y)) back++;
        else CHECK(near(out.direction(), -Y));
    }
    CHECK(back > 3500 && back < 4500);

    // From inside the glass at a flat angle nothing gets out
    Ray flat(Point3(-2, -1, 0), Vec3(2, 1, 0));
    hit.set_face_normal(flat, Y);
    for (int i = 0; i < 1000; i++) {
        glass.scatter(flat, hit, colour, out);
        CHECK(near(out.direction(), unit_vector(Vec3(2, -1, 0))));
    }
}

void camera() {
    // At (0, 0, 5), looking at the middle, 90 degrees high and twice as wide, everything sharp
    Camera cam(Point3(0, 0, 5), Point3(0, 0, 0), Y, 90, 2, 0, 5);
    CHECK(near(cam.get_ray(0.5, 0.5).origin(), Point3(0, 0, 5)));
    CHECK(near(unit_vector(cam.get_ray(0.5, 0.5).direction()), -Z));
    CHECK(near(cam.get_ray(0.5, 1).at(1), Point3(0, 5, 0)));
    CHECK(near(cam.get_ray(1, 0.5).at(1), Point3(10, 0, 0)));

    // With an open lens the rays start in different places but meet where the camera is focused
    Camera blurry(Point3(0, 0, 5), Point3(0, 0, 0), Y, 90, 2, 1, 5);
    Ray a = blurry.get_ray(0.5, 0.5), b = blurry.get_ray(0.5, 0.5);
    CHECK(!near(a.origin(), b.origin()));
    CHECK(near(a.at(1), Point3(0, 0, 0)) && near(b.at(1), Point3(0, 0, 0)));
}

void colours() {
    std::ostringstream out;
    write_color(out, Color(0, 0.25, 4), 1);    // 0.25 is half as bright on a screen, 4 is too bright
    write_color(out, Color(1, 1, 1), 4);       // four samples that add up to 1
    CHECK(out.str() == "0 128 255\n128 128 128\n");
}

// A dark red ball under the sky, 21 x 21 pixels
void tiny_picture() {
    const int size = 21;
    Sphere ball(Point3(0, 0, 0), 1, std::make_shared<Lambertian>(Color(0.6, 0.1, 0.1)));
    Camera cam(Point3(0, 0, 5), Point3(0, 0, 0), Y, 40, 1, 0, 5);

    auto pixel = [&](int x, int y) {
        Color sum;
        for (int i = 0; i < 400; i++) sum += ray_color(cam.get_ray(x / 20.0, y / 20.0), ball, 10);
        return sum / 400;
    };

    int red = 0;
    for (int y = 0; y < size; y++) {
        for (int x = 0; x < size; x++) {
            Color c = pixel(x, y);
            CHECK(c.x() >= 0 && c.x() <= 1 && c.y() >= 0 && c.y() <= 1 && c.z() >= 0 && c.z() <= 1);
            if (c.x() > 2 * c.z()) red++;
        }
    }
    // The ball fills a circle with a radius of 5.6 pixels, which is about 99 of them
    CHECK(red > 85 && red < 113);

    CHECK(near(pixel(10, 20), ray_color(cam.get_ray(0.5, 1), HittableList(), 10))); // plain sky
    CHECK(pixel(10, 20).x() < pixel(10, 0).x());                 // bluer at the top, whiter at the bottom
    CHECK(near(pixel(7, 10), pixel(13, 10), 0.05));              // the same on the left and the right
    CHECK(near(ray_color(cam.get_ray(0.5, 0.5), ball, 0), Color(0, 0, 0))); // no bounces left: no light
}

int main() {
    vectors();
    spheres();
    materials();
    camera();
    colours();
    tiny_picture();
    std::cout << (failed ? "Some checks failed\n" : "All checks passed\n");
    return failed ? 1 : 0;
}
