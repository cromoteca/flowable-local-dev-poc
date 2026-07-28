package com.flowable.example.pipeline.design;

import jakarta.servlet.DispatcherType;

import org.springframework.beans.factory.ObjectProvider;
import org.springframework.context.ApplicationContext;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Configuration;
import org.springframework.core.annotation.Order;
import org.springframework.http.HttpStatus;
import org.springframework.security.config.Customizer;
import org.springframework.security.config.annotation.web.builders.HttpSecurity;
import org.springframework.security.config.annotation.web.configuration.EnableWebSecurity;
import org.springframework.security.oauth2.jwt.JwtDecoder;
import org.springframework.security.web.SecurityFilterChain;
import org.springframework.security.web.authentication.HttpStatusEntryPoint;
import org.springframework.security.web.context.HttpSessionSecurityContextRepository;
import org.springframework.security.web.savedrequest.RequestCacheAwareFilter;
import org.springframework.security.web.util.matcher.AnyRequestMatcher;
import org.springframework.security.web.util.matcher.DispatcherTypeRequestMatcher;
import org.springframework.security.web.util.matcher.RequestHeaderRequestMatcher;
import org.springframework.security.web.util.matcher.RequestMatchers;

import com.flowable.autoconfigure.design.security.DesignHttpSecurityCustomizer;
import com.flowable.autoconfigure.design.security.DesignStaticResourceLocation;
import com.flowable.autoconfigure.design.security.servlet.DesignPathRequest;
import com.flowable.core.spring.security.web.savedrequest.MatchingRequestParameterNameRemovalRedirectFilter;
import com.flowable.design.security.spring.token.FlowableDesignJwtResourceServerConfigurer;

@Configuration(proxyBeanMethods = false)
@EnableWebSecurity
public class SecurityConfiguration {

    @Bean
    @Order(10)
    public SecurityFilterChain oauthDefaultSecurity(
            HttpSecurity http,
            ObjectProvider<DesignHttpSecurityCustomizer> httpSecurityCustomizers
    ) throws Exception {

        for (DesignHttpSecurityCustomizer customizer : httpSecurityCustomizers.orderedStream().toList()) {
            customizer.customize(http);
        }

        http.exceptionHandling(ex -> ex
                .defaultAuthenticationEntryPointFor(new HttpStatusEntryPoint(HttpStatus.UNAUTHORIZED),
                        RequestMatchers.not(AnyRequestMatcher.INSTANCE))
                .defaultAuthenticationEntryPointFor((req, res, e) -> {},
                        new DispatcherTypeRequestMatcher(DispatcherType.ERROR))
                .defaultAuthenticationEntryPointFor(new HttpStatusEntryPoint(HttpStatus.UNAUTHORIZED),
                        new RequestHeaderRequestMatcher("X-Requested-With", "XMLHttpRequest"))
        );

        http.authorizeHttpRequests(configurer -> configurer
                .requestMatchers(DesignPathRequest.toStaticResources().at(DesignStaticResourceLocation.FAVICON)).permitAll()
                .anyRequest().authenticated()
        );

        HttpSessionSecurityContextRepository repo = new HttpSessionSecurityContextRepository();
        repo.setDisableUrlRewriting(true);
        http.securityContext(sc -> sc.securityContextRepository(repo));

        http.addFilterAfter(new MatchingRequestParameterNameRemovalRedirectFilter(), RequestCacheAwareFilter.class);

        http.oauth2Login(Customizer.withDefaults());
        http.oauth2Client(Customizer.withDefaults());

        // Wire Bearer JWT validation only if a JwtDecoder is available and Flowable hasn't already registered its own
        ApplicationContext ctx = http.getSharedObject(ApplicationContext.class);
        JwtDecoder jwtDecoder = ctx.getBeanProvider(JwtDecoder.class).getIfAvailable();
        if (jwtDecoder != null && http.getConfigurer(FlowableDesignJwtResourceServerConfigurer.class) == null) {
            http.oauth2ResourceServer(rs -> rs.jwt(Customizer.withDefaults()));
        }

        return http.build();
    }
}
