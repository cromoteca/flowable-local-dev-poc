package com.flowable.example.pipeline.design.custom;

import java.io.IOException;
import java.util.Collection;
import java.util.Collections;

import org.eclipse.jgit.api.errors.GitAPIException;
import org.flowable.common.engine.api.delegate.event.AbstractFlowableEventListener;
import org.flowable.common.engine.api.delegate.event.FlowableEvent;
import org.flowable.common.engine.api.delegate.event.FlowableEventType;
import org.springframework.stereotype.Component;

import com.flowable.design.engine.api.event.DesignEventType;
import com.flowable.design.engine.api.event.PackageRevisionCreatedEvent;

@Component
public class CustomAppPublishListener extends AbstractFlowableEventListener {

    private final AddModelsToGitService addModelsToGitService;

    public CustomAppPublishListener(AddModelsToGitService addModelsToGitService) {
        this.addModelsToGitService = addModelsToGitService;
    }

    @Override
    public boolean isFailOnException() {
        return false;
    }

    @Override
    public Collection<? extends FlowableEventType> getTypes() {
        return Collections.singleton(DesignEventType.PACKAGE_REVISION_CREATED);
    }

    @Override
    public void onEvent(FlowableEvent event) {
        if (event instanceof PackageRevisionCreatedEvent) {
            packageRevisionCreated((PackageRevisionCreatedEvent) event);
        }
    }

    protected void packageRevisionCreated(PackageRevisionCreatedEvent event) {
        try {
            // event.getRevision().getExportBytes() is always null in 2026.1.0 - the entity field
            // is never populated by PackageRevisionBuilderImpl. The real zip bytes are only
            // available lazily via the event's own getExportBytes(), which assembles them on demand.
            this.addModelsToGitService.addZipToGitRepository(event.getRevision(), event.getExportBytes());
        } catch (IOException | GitAPIException e) {
            throw new RuntimeException(e);
        }
    }
}
