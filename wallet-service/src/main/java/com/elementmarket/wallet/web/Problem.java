package com.elementmarket.wallet.web;

import org.springframework.http.CacheControl;
import org.springframework.http.HttpHeaders;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
import org.springframework.web.ErrorResponseException;

/**
 * An error answer in the RFC 9457 shape every service uses (application/problem+json). Thrown, so a controller
 * reads as the one path that succeeds; Spring renders it because spring.mvc.problemdetails is enabled.
 */
class Problem extends ErrorResponseException {

    Problem(HttpStatus status, String detail) {
        super(status, ProblemDetail.forStatusAndDetail(status, detail), null);
        // The only member this service sent before; older clients still read the sentence from it.
        getBody().setProperty("error", detail);
    }

    static Problem badRequest(String detail) {
        return new Problem(HttpStatus.BAD_REQUEST, detail);
    }

    /** Nothing is wrong with the request; it can succeed in a moment. The database outage answers alike. */
    static Problem comeBack(String detail) {
        Problem problem = new Problem(HttpStatus.SERVICE_UNAVAILABLE, detail);
        problem.getHeaders().set(HttpHeaders.RETRY_AFTER, "5");
        problem.getHeaders().setCacheControl(CacheControl.noStore());
        return problem;
    }

    /** Adds a machine-readable cause next to the sentence. */
    Problem withReason(String reason) {
        getBody().setProperty("reason", reason);
        return this;
    }
}
