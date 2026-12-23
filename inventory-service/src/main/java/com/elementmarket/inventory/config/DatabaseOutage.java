package com.elementmarket.inventory.config;

import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.dao.DataAccessResourceFailureException;
import org.springframework.dao.TransientDataAccessException;
import org.springframework.http.HttpHeaders;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
import org.springframework.http.ResponseEntity;
import org.springframework.transaction.CannotCreateTransactionException;
import org.springframework.web.bind.annotation.ExceptionHandler;
import org.springframework.web.bind.annotation.RestControllerAdvice;

import java.sql.SQLTransientException;

/**
 * The database is away. Nothing is wrong with the request or the message then, and it works again when the database
 * does: a request gets a 503 that says when to come back, and a message returns to its queue (RabbitConfig).
 */
@RestControllerAdvice
class DatabaseOutage {

    private static final Logger log = LoggerFactory.getLogger(DatabaseOutage.class);
    private static final String RETRY_AFTER_SECONDS = "5";
    private static final String DETAIL = "The data cannot be read or changed right now. Try again in a few seconds.";

    /** The same answer the .NET services give (ExceptionHandlingMiddleware). The exceptions are those of {@link #caused}. */
    @ExceptionHandler({
        DataAccessResourceFailureException.class, TransientDataAccessException.class,
        CannotCreateTransactionException.class, SQLTransientException.class
    })
    ResponseEntity<ProblemDetail> tellTheCallerToComeBack(Exception outage) {
        log.error("The database is unavailable: {}", outage.getMessage());
        ProblemDetail problem = ProblemDetail.forStatusAndDetail(HttpStatus.SERVICE_UNAVAILABLE, DETAIL);
        problem.setProperty("error", DETAIL); // older clients read the sentence from it
        return ResponseEntity.of(problem)
                .header(HttpHeaders.RETRY_AFTER, RETRY_AFTER_SECONDS)
                .header(HttpHeaders.CACHE_CONTROL, "no-store")
                .build();
    }

    /** True when any cause in the chain says the database was unreachable or only temporarily unable to answer. */
    static boolean caused(Throwable failure) {
        for (Throwable cause = failure; cause != null; cause = cause.getCause()) {
            if (cause instanceof DataAccessResourceFailureException
                    || cause instanceof TransientDataAccessException
                    || cause instanceof CannotCreateTransactionException
                    || cause instanceof SQLTransientException) {
                return true;
            }
        }
        return false;
    }
}
