import { useEffect, useState } from "react";
import { useLocation } from "react-router-dom";
import {
  classifyParseFailure,
  classifyQualityFailure,
  classifyRetrievalFailure,
  getParseReliability,
  getPublicationQuality,
  getRetrievalReliability,
} from "../api/tenantQuality";
import { AppSurface } from "../components/AppSurface";
import {
  ParseReliabilityResult,
  PublicationQualityResult,
  RetrievalReliabilityResult,
  type ParseState,
  type QualityState,
  type RetrievalState,
} from "../components/PublicationQualityView";

export function PublicationQualityPage() {
  const location = useLocation();
  const [state, setState] = useState<QualityState>({ kind: "loading" });
  const [retrieval, setRetrieval] = useState<RetrievalState>({
    kind: "loading",
  });
  const [parsing, setParsing] = useState<ParseState>({ kind: "loading" });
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
    getParseReliability().then(
      (reliability) => live && setParsing({ kind: "loaded", reliability }),
      (error) =>
        live &&
        setParsing({
          kind: "error",
          failure: classifyParseFailure(error, navigator.onLine),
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
      <ParseReliabilityResult state={parsing} signInHref={signInHref} />
    </AppSurface>
  );
}
