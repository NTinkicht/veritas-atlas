import { useEffect, useState } from "react";
import { useLocation } from "react-router-dom";
import {
  classifyQualityFailure,
  classifyRetrievalFailure,
  getPublicationQuality,
  getRetrievalReliability,
} from "../api/tenantQuality";
import { AppSurface } from "../components/AppSurface";
import {
  PublicationQualityResult,
  RetrievalReliabilityResult,
  type QualityState,
  type RetrievalState,
} from "../components/PublicationQualityView";

export function PublicationQualityPage() {
  const location = useLocation();
  const [state, setState] = useState<QualityState>({ kind: "loading" });
  const [retrieval, setRetrieval] = useState<RetrievalState>({
    kind: "loading",
  });
  const signInHref = `/login?returnTo=${encodeURIComponent(`${location.pathname}${location.search}`)}`;

  useEffect(() => {
    let live = true;
    getPublicationQuality().then(
      (quality) => live && setState({ kind: "loaded", quality }),
      (error) =>
        live &&
        setState({
          kind: "error",
          failure: classifyQualityFailure(error, navigator.onLine),
        }),
    );
    getRetrievalReliability().then(
      (reliability) => live && setRetrieval({ kind: "loaded", reliability }),
      (error) =>
        live &&
        setRetrieval({
          kind: "error",
          failure: classifyRetrievalFailure(error, navigator.onLine),
        }),
    );
    return () => {
      live = false;
    };
  }, []);

  return (
    <AppSurface
      title="Publication quality"
      subtitle="Read-only counts of your organization's publication revisions and the published ones that need attention."
    >
      <PublicationQualityResult state={state} signInHref={signInHref} />
      <RetrievalReliabilityResult state={retrieval} signInHref={signInHref} />
    </AppSurface>
  );
}
