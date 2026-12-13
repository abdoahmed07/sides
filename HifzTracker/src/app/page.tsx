import { Suspense } from "react";
import { Today } from "@/components/Today";

export default function TodayPage() {
  // The part you have open is in the link (?part=…), which needs a Suspense boundary.
  return (
    <Suspense fallback={null}>
      <Today />
    </Suspense>
  );
}
